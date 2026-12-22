using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SessionCTRL.App.Views;

/// <summary>
/// Branded loading screen shown while SessionCTRL starts. It plays the animated SessionCTRL GIF
/// (Assets/Splash.gif) using frames decoded and composed with GDI+ so transparency and frame disposal match
/// the original animation, and presents it as a rounded, shadowed mist-blue card.
/// </summary>
public partial class SplashWindow : Window
{
    private readonly BitmapSource[] _frames;
    private readonly int[] _delaysMs;
    private readonly DispatcherTimer _timer;
    private int _index;

    public SplashWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionBadge.Text = version == null ? "SessionCTRL" : $"v{version.Major}.{version.Minor}.{version.Build}";

        (_frames, _delaysMs) = LoadAnimation();
        if (_frames.Length > 0)
        {
            GifImage.Source = _frames[0];
            _timer = new DispatcherTimer();
            _timer.Tick += (_, _) =>
            {
                if (_frames.Length <= 1) return;
                _index = (_index + 1) % _frames.Length;
                GifImage.Source = _frames[_index];
                _timer.Interval = TimeSpan.FromMilliseconds(_delaysMs[_index]);
            };
            Loaded += (_, _) =>
            {
                _timer.Interval = TimeSpan.FromMilliseconds(_delaysMs[0]);
                _timer.Start();
            };
            Closed += (_, _) => _timer.Stop();
        }
        else
        {
            _delaysMs = Array.Empty<int>();
            _timer = new DispatcherTimer { IsEnabled = false };
        }
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }

    /// <summary>Decodes every GIF frame into a frozen BGRA bitmap and returns the frames and their delays.</summary>
    private static (BitmapSource[] Frames, int[] Delays) LoadAnimation()
    {
        var frames = new List<BitmapSource>();
        var delays = new List<int>();
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/SessionCTRL;component/Assets/Splash.gif", UriKind.Absolute));
            if (resource == null) return (Array.Empty<BitmapSource>(), Array.Empty<int>());
            using var source = resource.Stream;
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            buffer.Position = 0;
            using var gif = System.Drawing.Image.FromStream(buffer);
            var dimension = new System.Drawing.Imaging.FrameDimension(gif.FrameDimensionsList[0]);
            var count = gif.GetFrameCount(dimension);
            int[]? frameDelays = null;
            try
            {
                var delayItem = gif.GetPropertyItem(0x5100);
                if (delayItem?.Value is { Length: >= 2 } bytes)
                {
                    frameDelays = new int[bytes.Length / 2];
                    for (var i = 0; i < frameDelays.Length; i++)
                        frameDelays[i] = Math.Max(30, BitConverter.ToUInt16(bytes, i * 2) * 10);
                }
            }
            catch (ArgumentException) { /* no frame delay metadata: use the default */ }

            var width = gif.Width;
            var height = gif.Height;
            for (var i = 0; i < count; i++)
            {
                gif.SelectActiveFrame(dimension, i);
                using var composed = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var graphics = System.Drawing.Graphics.FromImage(composed))
                {
                    graphics.Clear(System.Drawing.Color.FromArgb(255, 0xEA, 0xF3, 0xFB));
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(gif, 0, 0, width, height);
                }
                var bitmap = ToBitmapSource(composed);
                bitmap.Freeze();
                frames.Add(bitmap);
                delays.Add(frameDelays != null && i < frameDelays.Length ? frameDelays[i] : 100);
            }
        }
        catch (Exception)
        {
            // A missing or unsupported GIF must never block startup; the splash simply stays a mist card.
        }
        return (frames.ToArray(), delays.ToArray());
    }

    private static BitmapSource ToBitmapSource(System.Drawing.Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        var data = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < height; y++)
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * stride, stride);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    }
}
