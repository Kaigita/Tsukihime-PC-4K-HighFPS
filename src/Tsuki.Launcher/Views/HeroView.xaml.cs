using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Tsuki.Launcher.Views;

/// <summary>The banner of the Play page: the game's title art with the port's title over it, or a drawn moon until a game folder is set.</summary>
public partial class HeroView : UserControl
{
    /// <summary>How much wider than the banner the picture is drawn.</summary>
    private const double ArtScale = 1.25;

    /// <summary>How far the picture is moved right, as a fraction of the banner width: the moon of the title picture sits at its horizontal middle and belongs on the right, away from the text.</summary>
    private const double ArtShift = 0.116;

    /// <summary>Creates the banner.</summary>
    public HeroView()
    {
        InitializeComponent();
        Frame.SizeChanged += (_, e) =>
        {
            Frame.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 10, 10);
            PlaceArt();
        };
        Art.TargetUpdated += (_, _) => PlaceArt();
    }

    // A single compositor animation fades the entire composition, including the gradients
    // and logo shadow. Leave no overlay, animation loop or per-frame handler behind.
    internal void Reveal()
    {
        if (IsVisible && SystemParameters.ClientAreaAnimation)
        {
            Frame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(250))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop,
            });
        }
    }

    private void PlaceArt()
    {
        if (Frame.ActualWidth <= 0 || Frame.ActualHeight <= 0)
        {
            return;
        }

        Logo.Width = Math.Min(400, Math.Min(Frame.ActualWidth * 0.53, Frame.ActualHeight * 3.1));
        if (Art.Source is not BitmapSource bitmap)
        {
            return;
        }

        double width = Math.Min(Frame.ActualWidth * ArtScale, Frame.ActualHeight * 6.4);
        Art.Width = width;
        Art.Height = width * bitmap.PixelHeight / bitmap.PixelWidth;
        // Keep the moon centred when the launcher is narrow or maximised.
        double top = Math.Clamp(Frame.ActualHeight * 0.5 - width * 0.147,
            Math.Min(0, Frame.ActualHeight - Art.Height), 0);
        double left = Math.Max(Frame.ActualWidth * ArtShift, Frame.ActualWidth * 0.74 - width * 0.5);
        Art.Margin = new Thickness(left, top, 0, 0);
    }
}
