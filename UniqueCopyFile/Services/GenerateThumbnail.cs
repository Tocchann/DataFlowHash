using System.Drawing;
using System.IO;
using System.Windows.Media.Imaging;

namespace UniqueCopyFile.Services;

public class GenerateThumbnail
{
	public static void Generate( string filePath, string thumbFolder )
	{
		var bitmap = Generate( filePath );
		var thumbImage = SaveToBytes( bitmap );
		var hashValue = HashService.ComputeHash( thumbImage );
		var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
		File.WriteAllBytes( thumbPath, thumbImage );
	}
	public static BitmapImage Generate( string filePath )
	{
		var bitmap = new BitmapImage();
		bitmap.BeginInit();
		bitmap.UriSource = new Uri( filePath, UriKind.Absolute );
		bitmap.CacheOption = BitmapCacheOption.OnLoad;
		bitmap.DecodePixelWidth = 256; // 比率は維持
		bitmap.EndInit();
		bitmap.Freeze();
		return bitmap;
	}
	public static byte[] SaveToBytes( BitmapImage bitmap )
	{
		var frame = BitmapFrame.Create(bitmap);
		var encoder = new PngBitmapEncoder();
		encoder.Frames.Add( frame );
		using var stream = new MemoryStream();
		encoder.Save( stream );
		var thumbImage = stream.ToArray();
		return thumbImage;
	}
}
