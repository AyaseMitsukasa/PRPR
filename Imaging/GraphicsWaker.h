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

		/// For the event log. How the waking went since the last call: lots of work done, and how long the card took
		/// for one, which goes up as its clocks go down.
		static Platform::String^ TakeStatus();

		/// For the event log. The screens that are on, as left,top widthxheight in pixels.
		static Platform::String^ Screens();
	};
}
