#pragma once

namespace Imaging
{
	/// Keeps the graphics card out of its power-saving state for a moment. While it is in there, the first
	/// frames of a scroll come late, and the list then scrolls in leaps for many seconds.
	public ref class GraphicsWaker sealed
	{
	private:
		GraphicsWaker() {}

	public:
		/// Returns at once. Awake for this long after the last call; nothing runs after that.
		/// Full speed keeps the card at its highest clocks instead of about halfway, for more power.
		static void KeepAwake(int milliseconds, bool fullSpeed);
	};
}
