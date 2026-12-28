using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class SingleThreadUniqueCopyFile : IUniqueCopyFile
{
	// UIスレッド上でそのまま実行するシングルスレッド版
	public Task ExecuteAsync( string baseFolder, IProgress<(int progress, int total)> progress, CancellationToken cancellationToken )
	{
		var srcFolder = Path.Combine( baseFolder, "Source" );
		var contentsFolder = Path.Combine( baseFolder, "Contents" );
		var thumbFolder = Path.Combine( baseFolder, "Thumbnails" );
		// 処理総数を算出する
		string[] allFiles;
		// ここでカーソルを砂時計に変えておく(ファイルの列挙は時間がかかるので、砂時計を出して待機してもらう)
		using( var keepCursor = new KeepWaitCursor() )
		{
			allFiles = EnumAllFiles.EnumerateAllFiles( srcFolder, true ).ToArray();
		}
		if( !Directory.Exists( contentsFolder ) )
		{
			Directory.CreateDirectory( contentsFolder );
		}
		if( !Directory.Exists( thumbFolder ) )
		{
			Directory.CreateDirectory( thumbFolder );
		}
		int copyCount = 0;
		int totalCount = allFiles.Length;
		var prevTime = DateTime.Now;
		var refreshTime = TimeSpan.FromTicks( TimeSpan.TicksPerSecond / 2 ); // 0.5秒ごとに進捗を更新する
		foreach( var srcPath in allFiles )
		{
			// ユニークコンテンツとしてファイルをコピー
			var hashValue = HashService.ComputeHash( srcPath );
			var destPath = Path.Combine( contentsFolder, hashValue );
			destPath += Path.GetExtension( srcPath );
			if( !File.Exists( destPath ) )
			{
				progress.Report( (copyCount, totalCount) );
				cancellationToken.ThrowIfCancellationRequested();
				MessagePump.DoEvents();
				File.Copy( srcPath, destPath, true );
				// サムネイルを作成
				GenerateThumbnail.Generate( srcPath, thumbFolder );
			}
			// すでに更新済みが多くある場合は、ある程度時間の間隔をあけて、実行時間を短縮する
			else if( DateTime.Now - prevTime > refreshTime )
			{
				progress.Report( (copyCount, totalCount) );
				cancellationToken.ThrowIfCancellationRequested();
				MessagePump.DoEvents();
				prevTime = DateTime.Now;
			}
			copyCount++;
		}
		progress.Report( (copyCount, totalCount) );
		// 最終的に非同期処理として別枠実装するので、ひとまずここでは、タスクオブジェクトを返す
		return Task.CompletedTask;
	}
}

public static class MessagePump
{
	[StructLayout( LayoutKind.Sequential )]
	private struct POINT
	{
		public int X;
		public int Y;
	}
	/*
	typedef struct tagMSG
	{
		HWND        hwnd;
		UINT        message;
		WPARAM      wParam;
		LPARAM      lParam;
		DWORD       time;
		POINT       pt;
# ifdef _MAC
		DWORD       lPrivate;
#endif
	} MSG, *PMSG, NEAR *NPMSG, FAR *LPMSG;
	*/
	[StructLayout( LayoutKind.Sequential )]
	private struct MSG
	{
		public IntPtr hwnd;
		public uint message;
		public UIntPtr wParam;
		public IntPtr lParam;
		public uint time;
		public POINT pt;
	}

	[DllImport( "user32.dll" )]
	[return: MarshalAs( UnmanagedType.Bool )]
	private static extern bool PeekMessage(
		out MSG lpMsg,
		IntPtr hWnd,
		uint wMsgFilterMin,
		uint wMsgFilterMax,
		uint wRemoveMsg );

	[DllImport( "user32.dll" )]
	[return: MarshalAs( UnmanagedType.Bool )]
	private static extern bool TranslateMessage( ref MSG lpMsg );

	[DllImport( "user32.dll" )]
	private static extern IntPtr DispatchMessage( ref MSG lpMsg );

	private const uint PM_REMOVE = 0x0001;

	public static void DoEvents()
	{
		while( PeekMessage(
			out var msg,
			IntPtr.Zero,
			0,
			0,
			PM_REMOVE ) )
		{
			TranslateMessage( ref msg );
			DispatchMessage( ref msg );
		}
	}
}
public class KeepCursor : IDisposable
{
	public KeepCursor( Cursor cursor )
	{
		Trace.WriteLine( "Mouse.OverrideCursor = Cursors.Wait;" );
		Mouse.OverrideCursor = cursor ?? Cursors.Wait;
	}

	public void Dispose()
	{
		Trace.WriteLine( "Mouse.OverrideCursor = null;" );
		Mouse.OverrideCursor = null;
	}
}

public class KeepWaitCursor : KeepCursor
{
	public KeepWaitCursor() : base( Cursors.Wait ) { }
}
