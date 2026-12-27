#include "pch.h"
#include "GraphicsWaker.h"

#include <atomic>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <string>
#include <wrl/client.h>

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")

#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
#define CREATE_WAITABLE_TIMER_HIGH_RESOLUTION 0x00000002
#endif

using namespace Imaging;
using namespace Microsoft::WRL;
using namespace Windows::System::Threading;

namespace
{
	// Copying a picture about inside the card's own memory: enough for it to leave the power-saving
	// state, at the lowest priority so that it does not hold up what is drawn. Shows nothing.
	const UINT Width = 1920;
	const UINT Height = 1080;
	const int CopiesPerLot = 64;

	std::atomic<ULONGLONG> _until(0);
	std::atomic<bool> _running(false);
	std::atomic<bool> _failed(false);
	std::atomic<bool> _fullSpeed(false);

	// For the event log only
	std::atomic<int> _lots(0);
	std::atomic<int> _lotMicroseconds(0);
	std::atomic<int> _longestLot(0);

	// Only the one running work item uses these
	ComPtr<ID3D11Device> _device;
	ComPtr<ID3D11DeviceContext> _context;
	ComPtr<IDXGIDevice2> _signaller;
	ComPtr<ID3D11Texture2D> _first;
	ComPtr<ID3D11Texture2D> _second;
	ComPtr<ID3D11Texture2D> _readable;

	void Release()
	{
		_first.Reset();
		_second.Reset();
		_readable.Reset();
		_signaller.Reset();
		_context.Reset();
		_device.Reset();
	}

	bool Create()
	{
		if (_device)
		{
			return true;
		}
		if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0,
			D3D11_SDK_VERSION, &_device, nullptr, &_context)))
		{
			return false;
		}
		ComPtr<IDXGIDevice> dxgi;
		if (SUCCEEDED(_device.As(&dxgi)))
		{
			dxgi->SetGPUThreadPriority(-7);
		}
		_device.As(&_signaller);

		D3D11_TEXTURE2D_DESC desc = {};
		desc.Width = Width;
		desc.Height = Height;
		desc.MipLevels = 1;
		desc.ArraySize = 1;
		desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
		desc.SampleDesc.Count = 1;
		desc.Usage = D3D11_USAGE_DEFAULT;
		desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
		if (FAILED(_device->CreateTexture2D(&desc, nullptr, &_first)) ||
			FAILED(_device->CreateTexture2D(&desc, nullptr, &_second)))
		{
			return false;
		}
		desc.Width = 1;
		desc.Height = 1;
		desc.Usage = D3D11_USAGE_STAGING;
		desc.BindFlags = 0;
		desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
		return SUCCEEDED(_device->CreateTexture2D(&desc, nullptr, &_readable));
	}

	// Sleep(1) takes up to 16 ms here, long enough for the card to doze off again
	void Pause(HANDLE timer)
	{
		LARGE_INTEGER due;
		due.QuadPart = -10000;
		if (timer != nullptr && SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE))
		{
			WaitForSingleObjectEx(timer, 50, FALSE);
		}
		else
		{
			Sleep(1);
		}
	}

	// The card says when it is done. Asking it every so often, as below, leaves it idle for long enough
	// between lots to drop its clocks; waiting inside Map keeps them up but takes 40% of a processor core.
	bool WaitForSignal(HANDLE done)
	{
		if (FAILED(_signaller->EnqueueSetEvent(done)))
		{
			return false;
		}
		_context->Flush();
		while (WaitForSingleObjectEx(done, 500, FALSE) == WAIT_TIMEOUT)
		{
			if (FAILED(_device->GetDeviceRemovedReason()))
			{
				return false;
			}
		}
		return SUCCEEDED(_device->GetDeviceRemovedReason());
	}

	bool RunLot(HANDLE timer, HANDLE done)
	{
		for (int i = 0; i < CopiesPerLot; i += 2)
		{
			_context->CopyResource(_second.Get(), _first.Get());
			_context->CopyResource(_first.Get(), _second.Get());
		}
		if (_fullSpeed && done != nullptr && _signaller)
		{
			return WaitForSignal(done);
		}

		D3D11_BOX box = { 0, 0, 0, 1, 1, 1 };
		_context->CopySubresourceRegion(_readable.Get(), 0, 0, 0, 0, _first.Get(), 0, &box);
		_context->Flush();

		// Wait until the card has done it, so that work never piles up on a slow one
		for (;;)
		{
			D3D11_MAPPED_SUBRESOURCE mapped;
			auto result = _context->Map(_readable.Get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &mapped);
			if (SUCCEEDED(result))
			{
				_context->Unmap(_readable.Get(), 0);
				return true;
			}
			if (result != DXGI_ERROR_WAS_STILL_DRAWING)
			{
				return false;
			}
			Pause(timer);
		}
	}

	bool RunTimedLot(HANDLE timer, HANDLE done)
	{
		LARGE_INTEGER frequency, start, end;
		QueryPerformanceFrequency(&frequency);
		QueryPerformanceCounter(&start);
		auto result = RunLot(timer, done);
		QueryPerformanceCounter(&end);
		auto took = static_cast<int>((end.QuadPart - start.QuadPart) * 1000000 / frequency.QuadPart);
		_lots++;
		_lotMicroseconds += took;
		if (took > _longestLot)
		{
			_longestLot = took;
		}
		return result;
	}

	void Run()
	{
		auto timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
		auto done = CreateEventExW(nullptr, nullptr, 0, EVENT_ALL_ACCESS);
		do
		{
			while (GetTickCount64() < _until)
			{
				if (!Create() || !RunTimedLot(timer, done))
				{
					// No card, or it was reset or removed: do without from here on
					Release();
					_failed = true;
					break;
				}
				Pause(timer);
			}
			_running = false;
			// Asked again just as this was ending
		} while (!_failed && GetTickCount64() < _until && !_running.exchange(true));
		if (timer != nullptr)
		{
			CloseHandle(timer);
		}
		if (done != nullptr)
		{
			CloseHandle(done);
		}
	}
}

void GraphicsWaker::KeepAwake(int milliseconds, bool fullSpeed)
{
	if (_failed || milliseconds <= 0)
	{
		return;
	}
	_fullSpeed = fullSpeed;
	_until = GetTickCount64() + milliseconds;
	if (!_running.exchange(true))
	{
		try
		{
			ThreadPool::RunAsync(ref new WorkItemHandler([](Windows::Foundation::IAsyncAction^) { Run(); }),
				WorkItemPriority::Normal, WorkItemOptions::TimeSliced);
		}
		catch (Platform::Exception^)
		{
			_running = false;
		}
	}
}

Platform::String^ GraphicsWaker::TakeStatus()
{
	auto lots = _lots.exchange(0);
	auto total = _lotMicroseconds.exchange(0);
	auto longest = _longestLot.exchange(0);
	wchar_t text[96];
	swprintf_s(text, L"%s lots=%d lot=%.1fms longest=%.1fms", _failed ? L"failed" : _running ? L"on" : L"off",
		lots, lots > 0 ? total / 1000.0 / lots : 0.0, longest / 1000.0);
	return ref new Platform::String(text);
}

Platform::String^ GraphicsWaker::Screens()
{
	std::wstring text;
	ComPtr<IDXGIFactory1> factory;
	if (SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))))
	{
		ComPtr<IDXGIAdapter1> adapter;
		for (UINT a = 0; factory->EnumAdapters1(a, &adapter) == S_OK; a++)
		{
			ComPtr<IDXGIOutput> output;
			for (UINT o = 0; adapter->EnumOutputs(o, &output) == S_OK; o++)
			{
				DXGI_OUTPUT_DESC desc;
				if (SUCCEEDED(output->GetDesc(&desc)) && desc.AttachedToDesktop)
				{
					auto r = desc.DesktopCoordinates;
					wchar_t one[64];
					swprintf_s(one, L" %d,%d %dx%d", static_cast<int>(r.left), static_cast<int>(r.top),
						static_cast<int>(r.right - r.left), static_cast<int>(r.bottom - r.top));
					text += one;
				}
				output.Reset();
			}
			adapter.Reset();
		}
	}
	return ref new Platform::String(text.c_str());
}
