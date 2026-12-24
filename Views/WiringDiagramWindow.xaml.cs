using System;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ClonePCM.Views
{
    public partial class WiringDiagramWindow : Window
    {
        public WiringDiagramWindow(string title, string imagePath)
        {
            InitializeComponent();
            TitleText.Text = title;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(imagePath, UriKind.Absolute);
            bmp.EndInit();
            DiagramImage.Source = bmp;
        }

        private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ImageScale != null)
            {
                ImageScale.ScaleX = e.NewValue;
                ImageScale.ScaleY = e.NewValue;
            }
        }
    }
}
