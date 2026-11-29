using System.Runtime.InteropServices;

namespace DataSend {
    /// <summary>
    /// Gebündelte native Win32-API-Aufrufe (P/Invoke) für die Oberfläche.
    /// </summary>
    internal static class NativeMethods {
        // Weist einem Steuerelement ein Windows-Theme zu (z. B. dunkle Scrollbars im Dark-Mode).
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        internal static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string? pszSubIdList);

        // Fensterverschiebung/-handling für randlose Fenster (Custom-Chrome).
        [DllImport("user32.dll")]
        internal static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        internal static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        internal const int WM_NCLBUTTONDOWN = 0xA1;
        internal const int HT_CAPTION = 0x2;

        // Ändert die Stapelreihenfolge eines Fensters, ohne es zu bewegen oder zu aktivieren.
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        internal static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        internal const uint SWP_NOSIZE = 0x0001;
        internal const uint SWP_NOMOVE = 0x0002;
        internal const uint SWP_NOACTIVATE = 0x0010;

        // Zeichnen des Fensterrahmens für themenkonforme Eingabefelder.
        [DllImport("user32.dll")]
        internal static extern IntPtr GetWindowDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll")]
        internal static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        internal static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        internal static extern int SetWindowLong(IntPtr hWnd, int index, int value);

        internal const int GWL_STYLE = -16;
        internal const int WS_HSCROLL = 0x00100000;

        internal const uint RDW_INVALIDATE = 0x0001;
        internal const uint RDW_FRAME = 0x0400;

        // Abgerundete Fensterecken und Rahmenfarbe unter Windows 11 (auf älteren Systemen wirkungslos).
        [DllImport("dwmapi.dll")]
        internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        internal const int DWMWA_BORDER_COLOR = 34;
        internal const int DWMWCP_ROUND = 2;
    }
}
