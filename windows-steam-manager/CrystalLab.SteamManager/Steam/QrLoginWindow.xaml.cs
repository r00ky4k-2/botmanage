using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using QRCoder;

namespace CrystalLab.SteamManager.Steam;

public partial class QrLoginWindow : Window
{
    public QrLoginWindow() => InitializeComponent();

    public void SetChallenge(string challengeUrl)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(challengeUrl, QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data).GetGraphic(12);
        using var stream = new MemoryStream(png);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        QrImage.Source = bitmap;
        StatusLabel.Text = "Ожидаем подтверждения в Steam Mobile…";
    }

    public void SetStatus(string status) => StatusLabel.Text = status;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
