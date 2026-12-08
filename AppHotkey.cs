using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MusicBar
{
    internal sealed class AppHotkey : NativeWindow, IDisposable
    {
        private const int Id = 0x4D42;
        private const uint ModNoRepeat = 0x4000;
        private readonly Action pressed;
        private int registeredKey, registeredModifiers;
        internal bool Registered { get; private set; }

        internal AppHotkey(Action pressed) { this.pressed = pressed; }

        internal bool Register(int modifiers, int key)
        {
            if (!AppSettings.ValidHotkey(key, modifiers)) return false;
            if (Registered && registeredKey == key && registeredModifiers == modifiers) return true;
            if (Handle == IntPtr.Zero) CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
            Unregister();
            Registered = RegisterHotKey(Handle, Id, (uint)modifiers | ModNoRepeat, (uint)key);
            if (Registered) { registeredKey = key; registeredModifiers = modifiers; }
            return Registered;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && message.WParam.ToInt32() == Id)
            {
                int combination = message.LParam.ToInt32();
                if (Registered && (combination >> 16) == registeredKey && (combination & 0xF) == registeredModifiers)
                    pressed();
                return;
            }
            base.WndProc(ref message);
        }
        internal static string Describe(int key, int modifiers)
        {
            string name = key >= 0x30 && key <= 0x39 ? ((char)key).ToString() : ((Keys)key).ToString();
            switch (key)
            {
                case 0xBA: name = ";"; break; case 0xBB: name = "+"; break;
                case 0xBC: name = ","; break; case 0xBD: name = "-"; break;
                case 0xBE: name = "."; break; case 0xBF: name = "/"; break;
                case 0xC0: name = "`"; break; case 0xDB: name = "["; break;
                case 0xDC: name = "\\"; break; case 0xDD: name = "]"; break;
                case 0xDE: name = "'"; break;
            }
            return ((modifiers & 2) != 0 ? "Ctrl + " : "") +
                ((modifiers & 1) != 0 ? "Alt + " : "") +
                ((modifiers & 4) != 0 ? "Shift + " : "") + name;
        }
        internal void Unregister()
        {
            if (Registered) UnregisterHotKey(Handle, Id);
            Registered = false;
        }
        public void Dispose()
        {
            Unregister();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
