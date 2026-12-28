using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Poe2Pricer.App;

// Whether the player did something since the last question: pressed a mouse button, turned the
// wheel, or pressed a key that moves the character or closes or turns a panel. After a read by
// key the labels stand still while the view may move, so they are taken away
// (OverlayEngine.PlayerActed). Only the state of these few keys is asked, nothing is recorded
// and nothing is sent. The wheel has no state to ask: Windows reports it (raw input), only
// while the question is being asked, that is while something is read or shown.
public sealed class PlayerInput : IDisposable
{
    // The mouse's five buttons, W A S D, the arrow keys, space (dodge); Esc, Enter, Tab, I
    // (inventory), Page Up, Page Down.
    private static readonly int[] Watched = [0x01, 0x02, 0x04, 0x05, 0x06, 0x57, 0x41, 0x53, 0x44, 0x25, 0x26, 0x27, 0x28, 0x20, 0x1B, 0x0D, 0x09, 0x49, 0x21, 0x22];

    // A key already held at the press of the hotkey (stopping from a walk, the end of a click)
    // counts after this: whoever walks on is no longer where the picture was taken.
    private static readonly TimeSpan HeldCounts = TimeSpan.FromSeconds(.3);

    private readonly long[] heldSince = new long[Watched.Length];
    private long askedAt;

    private readonly Dispatcher dispatcher;
    private readonly DispatcherTimer rest;
    private readonly HwndSource window;
    private bool listening; // on the dispatcher's thread
    private int wheel;
    // How the raw input answers (tests): registered or the error of Windows, what came.
    internal string Heard { get; private set; } = "not asked";
    private int messages;

    // On the dispatcher's thread.
    public PlayerInput(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        window = new HwndSource(new HwndSourceParameters("poe-pricer-tw wheel") { ParentWindow = -3 /* HWND_MESSAGE */, WindowStyle = 0, Width = 0, Height = 0 });
        window.AddHook(Message);
        rest = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (Environment.TickCount64 - Interlocked.Read(ref askedAt) > 1000)
                Listen(false);
        }, dispatcher) { IsEnabled = false };
    }

    // From now on: what was done before counts no more, what is held now was held before.
    public void Watch()
    {
        long now = Environment.TickCount64;
        Interlocked.Exchange(ref askedAt, now);
        dispatcher.BeginInvoke(DispatcherPriority.Send, () => Listen(true));
        for (int i = 0; i < Watched.Length; i++)
            heldSince[i] = (GetAsyncKeyState(Watched[i]) & 0x8000) != 0 ? now : 0;
        Interlocked.Exchange(ref wheel, 0);
    }

    // Since Watch or the last question. No time is taken for "long ago" here: while the picture
    // is being read the processor is busy and the questions can be far apart.
    public bool Acted()
    {
        long now = Environment.TickCount64;
        Interlocked.Exchange(ref askedAt, now);
        bool acted = Interlocked.Exchange(ref wheel, 0) != 0;
        for (int i = 0; i < Watched.Length; i++)
        {
            short state = GetAsyncKeyState(Watched[i]);
            if ((state & 0x8000) == 0)
            {
                // Pressed and released between two questions; one let go that was held is none.
                acted |= heldSince[i] == 0 && (state & 1) != 0;
                heldSince[i] = 0;
            }
            else if (heldSince[i] == 0)
            {
                heldSince[i] = now;
                acted = true;
            }
            else
                acted |= now - heldSince[i] > HeldCounts.TotalMilliseconds;
        }
        return acted;
    }

    // Raw input of the mouse to a window nobody sees, also while the game is in front.
    private void Listen(bool on)
    {
        if (on == listening)
            return;
        var mouse = new RAWINPUTDEVICE { UsagePage = 1, Usage = 2, Flags = on ? 0x100u /* RIDEV_INPUTSINK */ : 1u /* RIDEV_REMOVE */, Target = on ? window.Handle : 0 };
        bool done = RegisterRawInputDevices([mouse], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        Heard = done ? $"registered {on}" : $"error {Marshal.GetLastWin32Error()}";
        listening = done ? on : listening;
        rest.IsEnabled = listening;
    }

    private nint Message(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x00FF /* WM_INPUT */)
        {
            uint size = (uint)Marshal.SizeOf<RAWMOUSEINPUT>();
            messages++;
            uint got;
            if ((got = GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, out var input, ref size, (uint)Marshal.SizeOf<RAWINPUTHEADER>())) != uint.MaxValue
                && input.Header.Type == 0 /* RIM_TYPEMOUSE */ && (input.ButtonFlags & 0x0C00 /* wheel, tilt wheel */) != 0)
                Interlocked.Exchange(ref wheel, 1);
            Heard = $"{messages} messages, last {(int)got} bytes, type {input.Header.Type}, buttons {input.ButtonFlags:X}";
        }
        return 0;
    }

    public void Dispose()
    {
        if (!dispatcher.CheckAccess())
        {
            dispatcher.Invoke(Dispose);
            return;
        }
        rest.Stop();
        Listen(false);
        window.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTHEADER { public uint Type, Size; public nint Device, Param; }
    // RAWINPUT with its RAWMOUSE: two bytes of padding stand between Flags and the buttons.
    [StructLayout(LayoutKind.Sequential)]
    private struct RAWMOUSEINPUT
    {
        public RAWINPUTHEADER Header;
        public ushort Flags, Padding, ButtonFlags, ButtonData;
        public uint RawButtons;
        public int LastX, LastY;
        public uint ExtraInformation;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint input, uint command, out RAWMOUSEINPUT data, ref uint size, uint headerSize);
}
