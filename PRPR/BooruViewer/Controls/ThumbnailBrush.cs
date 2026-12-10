using System;
using Windows.Foundation;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace PRPR.BooruViewer.Controls
{
    /// <summary>
    /// Paints a list thumbnail from a composition LoadedImageSurface, fitted like
    /// Stretch="UniformToFill". XAML throws away the decoded pictures of an Image that has left
    /// the screen (the list page while an image page is open), and decoding a whole screen of
    /// samples again on the way back makes scrolling stutter. This surface belongs to the brush,
    /// so it is still there when the list comes back.
    /// </summary>
    public sealed class ThumbnailBrush : XamlCompositionBrushBase
    {
        private CompositionSurfaceBrush _brush;
        private LoadedImageSurface _surface;

        public string Url { get; private set; }

        /// <summary>The largest size (DIPs) the picture was asked to decode at.</summary>
        public Size DecodeSize { get; private set; }

        /// <summary>Raised once the picture has been decoded, or has failed to.</summary>
        public event TypedEventHandler<ThumbnailBrush, LoadedImageSourceLoadStatus> LoadCompleted;

        protected override void OnConnected()
        {
            EnsureBrush();
            if (CompositionBrush == null)
            {
                CompositionBrush = _brush;
            }
        }

        protected override void OnDisconnected()
        {
            // Keep the surface: the list page comes back and should not decode it all again
        }

        private void EnsureBrush()
        {
            if (_brush == null)
            {
                _brush = Window.Current.Compositor.CreateSurfaceBrush();
                _brush.Stretch = CompositionStretch.UniformToFill;
                _brush.HorizontalAlignmentRatio = 0.5f;
                _brush.VerticalAlignmentRatio = 0.5f;
                _brush.Surface = _surface;
            }
        }

        /// <summary>Starts decoding url to fit within decodeSize (DIPs). Shows nothing until it is ready.</summary>
        public void Load(string url, Size decodeSize)
        {
            var old = _surface;
            Url = url;
            DecodeSize = decodeSize;
            var surface = decodeSize.Width > 0 && decodeSize.Height > 0
                ? LoadedImageSurface.StartLoadFromUri(new Uri(url), decodeSize)
                : LoadedImageSurface.StartLoadFromUri(new Uri(url));
            _surface = surface;
            surface.LoadCompleted += (s, e) =>
            {
                if (surface == _surface)
                {
                    LoadCompleted?.Invoke(this, e.Status);
                }
            };
            EnsureBrush();
            _brush.Surface = surface;
            old?.Dispose();
        }

        public void Clear()
        {
            Url = null;
            DecodeSize = default(Size);
            if (_brush != null)
            {
                _brush.Surface = null;
            }
            _surface?.Dispose();
            _surface = null;
        }

        public Size DecodedPhysicalSize => _surface != null ? _surface.DecodedPhysicalSize : default(Size);
    }
}
