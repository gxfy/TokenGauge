using System.Runtime.InteropServices;

namespace TokenGauge;

internal static class DoubaoDesktopPage
{
    internal const string ActivityUrl = "https://www.doubao.com/pc/agent-explore?enter_method=fixed_entry";
    internal static string LaunchUrl => "doubao://doubaoapp/open-url?url=" + Uri.EscapeDataString(ActivityUrl) + "&needlaunchlog=1";

    internal static Task<bool> TryOpenAsync(CancellationToken ct)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            if (ct.IsCancellationRequested)
            {
                completion.TrySetCanceled(ct);
                return;
            }
            var execute = new ShellExecuteInfo
            {
                Size = (uint)Marshal.SizeOf<ShellExecuteInfo>(),
                Mask = 0x100 | 0x400, // SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI
                File = LaunchUrl,
                Show = 4 // SW_SHOWNOACTIVATE
            };
            completion.TrySetResult(ShellExecuteEx(ref execute));
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(ct);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public uint Size, Mask;
        public nint Window;
        public string? Verb, File, Parameters, Directory;
        public int Show;
        public nint Instance, IdList;
        public string? Class;
        public nint ClassKey;
        public uint HotKey;
        public nint IconOrMonitor, Process;
    }

    [DllImport("shell32.dll", EntryPoint = "ShellExecuteExW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo execute);
}
