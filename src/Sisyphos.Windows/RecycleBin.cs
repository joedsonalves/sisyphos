using Microsoft.VisualBasic.FileIO;

namespace Sisyphos.Windows;

/// <summary>Sends a folder to the Recycle Bin, where the operator can still get it back.</summary>
/// <remarks>
/// ⚠️ <b>Not <c>Directory.Delete</c>.</b> What goes when the operator deletes a session is the pair's
/// whole memory of the project — the charter a supervisor may have rewritten over weeks, every turn,
/// every verdict. "Delete" in a window on Windows means the Recycle Bin, and an operator who clicks it
/// at the wrong session at 2am should be one right-click away from having it back, not one backup away.
/// </remarks>
public static class RecycleBin
{
    public static void Send(string folder) =>
        FileSystem.DeleteDirectory(folder, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
}
