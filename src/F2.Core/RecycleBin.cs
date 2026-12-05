using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace F2.Core;

public sealed record RecycledItem(string OriginalPath, string? RecyclePath);
public sealed record RecycleResult(IReadOnlyList<RecycledItem> Completed, string? Error);

[SupportedOSPlatform("windows")]
public static partial class RecycleBin
{
    private const uint NoConnectedElements = 0x2000;
    private const uint NoConfirmation = 0x0010;
    private const uint WarnIfPermanent = 0x4000;
    private const uint RecycleOnDelete = 0x00080000;
    private const uint AllowUndo = 0x40;
    private const uint DesktopAbsoluteParsing = 0x80028000;
    private static readonly Guid ShellItemId = typeof(IShellItem).GUID;
    private static readonly Guid FileOperationClass = new("3ad05575-8857-4850-9277-11b85bdb8e09");

    public static Task<RecycleResult> SendAsync(IEnumerable<string> selections, nint owner) => RunShell(() =>
    {
        string[] sources = FileEdits.RecycleSources(selections);
        var completed = new List<RecycledItem>();
        foreach (string source in sources)
        {
            try
            {
                var progress = new DeleteProgress();
                IFileOperation operation = OpenOperation(owner,
                    NoConnectedElements | NoConfirmation | WarnIfPermanent | RecycleOnDelete | AllowUndo);
                try
                {
                    WithShellItem(source, item => operation.DeleteItem(item, progress));
                    operation.PerformOperations();
                    operation.GetAnyOperationsAborted(out bool aborted);
                    if (!Path.Exists(source))
                    {
                        completed.Add(new RecycledItem(source, progress.RecyclePath));
                    }
                    if (aborted || Path.Exists(source))
                    {
                        return new RecycleResult(completed, "Windows did not finish deleting the selection.");
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(operation);
                }
            }
            catch (COMException error)
            {
                return new RecycleResult(completed, error.HResult == unchecked((int)0x80004004)
                    ? "Windows canceled the deletion or the Recycle Bin is unavailable." : error.Message);
            }
        }
        return new RecycleResult(completed, null);
    });

    public static Task RestoreAsync(RecycledItem item, nint owner) => RunShell(() =>
    {
        if (item.RecyclePath is not { } recyclePath)
        {
            throw new IOException("Windows did not provide a Recycle Bin entry for this item.");
        }
        string original = LocalPaths.Normalize(item.OriginalPath);
        string parent = Path.GetDirectoryName(original)!;
        LocalPaths.RequireOrdinaryPath(parent);
        if (Path.Exists(original))
        {
            throw new IOException($"An item named “{Path.GetFileName(original)}” already exists in the original folder.");
        }

        IFileOperation operation = OpenOperation(owner, NoConnectedElements);
        try
        {
            WithShellItem(recyclePath, recycled => WithShellItem(parent, folder =>
                operation.MoveItem(recycled, folder, Path.GetFileName(original), null)));
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if (aborted || !Path.Exists(original))
            {
                throw new IOException("Windows did not restore the item from the Recycle Bin.");
            }
            return true;
        }
        catch (COMException error)
        {
            throw new IOException("Windows could not restore the item from the Recycle Bin.", error);
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
        }
    });

    private static Task<T> RunShell<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                result.SetResult(action());
            }
            catch (Exception error)
            {
                result.SetException(error);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private static IFileOperation OpenOperation(nint owner, uint flags)
    {
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClass, true)!)!;
        try
        {
            operation.SetOperationFlags(flags);
            operation.SetOwnerWindow(owner);
            return operation;
        }
        catch
        {
            Marshal.ReleaseComObject(operation);
            throw;
        }
    }

    private static void WithShellItem(string path, Action<IShellItem> action)
    {
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, ShellItemId, out IShellItem item));
        try
        {
            action(item);
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint bindContext, in Guid handler, in Guid interfaceId, out nint result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IShellItem item, IShellItem destination,
            [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink? sink);
        void MoveItems(nint items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        void CopyItems(nint items, IShellItem destination);
        void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
        void DeleteItems(nint items);
        void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string templateName, nint sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        void StartOperations();
        void FinishOperations(int result);
        void PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        void PreMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void PostMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        void PreCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void PostCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        void PreDeleteItem(uint flags, IShellItem item);
        void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
        void PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IShellItem? created);
        void UpdateProgress(uint total, uint done);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class DeleteProgress : IFileOperationProgressSink
    {
        public string? RecyclePath { get; private set; }

        public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created)
        {
            if (result >= 0 && created is not null)
            {
                try
                {
                    created.GetDisplayName(DesktopAbsoluteParsing, out string path);
                    RecyclePath = path;
                }
                catch (COMException)
                {
                    // Windows may omit a parseable name. The item can still be restored from Explorer.
                }
            }
        }

        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, IShellItem item, string name) { }
        public void PostRenameItem(uint flags, IShellItem item, string name, int result, IShellItem? created) { }
        public void PreMoveItem(uint flags, IShellItem item, IShellItem folder, string name) { }
        public void PostMoveItem(uint flags, IShellItem item, IShellItem folder, string name, int result, IShellItem? created) { }
        public void PreCopyItem(uint flags, IShellItem item, IShellItem folder, string name) { }
        public void PostCopyItem(uint flags, IShellItem item, IShellItem folder, string name, int result, IShellItem? created) { }
        public void PreDeleteItem(uint flags, IShellItem item)
        {
            const uint recycleIfPossible = 0x80;
            if ((flags & recycleIfPossible) == 0)
            {
                throw new COMException("Windows did not offer to recycle this item.", unchecked((int)0x80004004));
            }
        }
        public void PreNewItem(uint flags, IShellItem folder, string name) { }
        public void PostNewItem(uint flags, IShellItem folder, string name, string template, uint attributes, int result, IShellItem? created) { }
        public void UpdateProgress(uint total, uint done) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }
}
