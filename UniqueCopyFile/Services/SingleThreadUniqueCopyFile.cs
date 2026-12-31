using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class SingleThreadUniqueCopyFile : IUniqueCopyFile
{
	// UIスレッド上でそのまま実行するシングルスレッド版
	public Task ExecuteAsync( string baseFolder, IProgress<int> progress, CancellationToken cancellationToken )
	{
		cancellationToken.ThrowIfCancellationRequested();
		IUniqueCopyFile.CreateDestFolders( baseFolder, "Single", out var contentsFolder, out var thumbFolder );
		// 処理総数を算出する
		string[] allFiles;
		// ここでカーソルを砂時計に変えておく(ファイルの列挙は時間がかかるので、砂時計を出して待機してもらう)
		using( var keepCursor = new KeepWaitCursor() )
		{
			var srcFolder = Path.Combine( baseFolder, "Source" );
			allFiles = EnumAllFiles.EnumerateAllFiles( srcFolder, true ).ToArray();
		}
		int totalCount = allFiles.Length;
		var prevTime = DateTime.Now;
		var refreshTime = TimeSpan.FromTicks( TimeSpan.TicksPerSecond / 2 ); // 0.5秒ごとに進捗を更新する
		foreach( var srcPath in allFiles )
		{
			// ユニークコンテンツとしてファイルをコピー
			var hashValue = HashService.ComputeHash( srcPath );
			var destPath = Path.Combine( contentsFolder, hashValue );
			destPath += Path.GetExtension( srcPath );
			// カウントアップはプログレスバーを呼び出した先で行っているので必ず呼び出さないとダメ
			progress.Report( totalCount );
			cancellationToken.ThrowIfCancellationRequested();
			if( !File.Exists( destPath ) )
			{
				MessagePump.DoEvents();
				File.Copy( srcPath, destPath, true );
				// サムネイルを作成
				GenerateThumbnail.Generate( srcPath, thumbFolder );
			}
			// すでに更新済みが多くある場合は、ある程度時間の間隔をあけて、実行時間を短縮する
			else if( DateTime.Now - prevTime > refreshTime )
			{
				cancellationToken.ThrowIfCancellationRequested();
				MessagePump.DoEvents();
				prevTime = DateTime.Now;
			}
		}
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
	private readonly bool _overridden;

	public KeepCursor( Cursor cursor )
	{
		if( Thread.CurrentThread.GetApartmentState() != ApartmentState.STA )
		{
			return;
		}
		Trace.WriteLine( "Mouse.OverrideCursor = Cursors.Wait;" );
		Mouse.OverrideCursor = cursor ?? Cursors.Wait;
		_overridden = true;
	}

	public void Dispose()
	{
		if( _overridden )
		{
			Trace.WriteLine( "Mouse.OverrideCursor = null;" );
			Mouse.OverrideCursor = null;
		}
	}
}

public class KeepWaitCursor : KeepCursor
{
	public KeepWaitCursor() : base( Cursors.Wait ) { }
}
