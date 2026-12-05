using QRCoder;

namespace Kokomija.Services
{
    /// <summary>QR codes as inline SVG: drawn here, so the address never passes through an outside service.</summary>
    public static class QrImages
    {
        public static string Svg(string address)
        {
            using var data = new QRCodeGenerator().CreateQrCode(address, QRCodeGenerator.ECCLevel.Q);
            return new SvgQRCode(data).GetGraphic(8);
        }
    }
}
