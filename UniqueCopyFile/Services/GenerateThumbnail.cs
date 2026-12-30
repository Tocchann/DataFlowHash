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
	public static BitmapSource Generate( string filePath )
	{
		const int maxLength = 256;
		using var stream = new FileStream( filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
			64 * 1024, FileOptions.SequentialScan );
		var decoder = BitmapDecoder.Create( stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None );
		var sourceFrame = decoder.Frames[0];
		var sourceWidth = sourceFrame.PixelWidth;
		var sourceHeight = sourceFrame.PixelHeight;

		stream.Position = 0;
		var bitmap = new BitmapImage();
		bitmap.BeginInit();
		bitmap.StreamSource = stream;
		bitmap.CacheOption = BitmapCacheOption.OnLoad;
		if( sourceWidth > maxLength || sourceHeight > maxLength )
		{
			if( sourceWidth >= sourceHeight )
			{
				bitmap.DecodePixelWidth = maxLength;
			}
			else
			{
				bitmap.DecodePixelHeight = maxLength;
			}
		}
		bitmap.EndInit();
		bitmap.Freeze();
		return bitmap;
	}
	public static byte[] SaveToBytes( BitmapSource bitmap )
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
