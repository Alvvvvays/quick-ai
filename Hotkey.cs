using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace QuickAI
{
    internal sealed class Hotkey : IEquatable<Hotkey>
    {
        internal static readonly Hotkey Default = new Hotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.Space);
        private static readonly Key[] NavigationKeys = {
            Key.Space, Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End,
            Key.PageUp, Key.PageDown, Key.Insert, Key.Delete
        };

        internal ModifierKeys Modifiers { get; private set; }
        internal Key MainKey { get; private set; }
        internal uint ModifierFlags { get { return (uint)Modifiers; } }
        internal uint VirtualKey { get { return (uint)KeyInterop.VirtualKeyFromKey(MainKey); } }
        internal string Display { get { return Format(true); } }

        private Hotkey(ModifierKeys modifiers, Key key)
        {
            Modifiers = modifiers;
            MainKey = key;
        }

        internal static bool TryFromKeys(ModifierKeys mods, Key key, out Hotkey result)
        {
            result = null;
            const ModifierKeys ctrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
            if ((mods & ctrlAlt) == 0 || (mods & ~(ctrlAlt | ModifierKeys.Shift)) != 0) return false;
            if ((mods & ctrlAlt) == ctrlAlt && key == Key.Delete) return false;
            if (!(key >= Key.A && key <= Key.Z) &&
                !(key >= Key.D0 && key <= Key.D9) &&
                !(key >= Key.F1 && key <= Key.F24) &&
                Array.IndexOf(NavigationKeys, key) < 0) return false;
            result = new Hotkey(mods, key);
            return true;
        }

        internal static bool TryParse(string stored, out Hotkey result)
        {
            result = null;
            if (String.IsNullOrWhiteSpace(stored)) return false;
            var fields = stored.Split('+');
            if (fields.Length < 2 || fields.Length > 4) return false;
            ModifierKeys mods = ModifierKeys.None;
            for (int i = 0; i < fields.Length - 1; i++)
            {
                ModifierKeys part;
                switch (fields[i].Trim().ToUpperInvariant())
                {
                    case "CTRL": case "CONTROL": part = ModifierKeys.Control; break;
                    case "ALT": part = ModifierKeys.Alt; break;
                    case "SHIFT": part = ModifierKeys.Shift; break;
                    default: return false;
                }
                if ((mods & part) != 0) return false;
                mods |= part;
            }
            string name = fields[fields.Length - 1].Trim().ToUpperInvariant();
            Key key = Key.None;
            if (name.Length == 1 && name[0] >= 'A' && name[0] <= 'Z')
                key = Key.A + (name[0] - 'A');
            else if (name.Length == 1 && name[0] >= '0' && name[0] <= '9')
                key = Key.D0 + (name[0] - '0');
            else if (name.Length >= 2 && name.Length <= 3 && name[0] == 'F')
            {
                int number;
                if (!Int32.TryParse(name.Substring(1), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out number) || number < 1 || number > 24)
                    return false;
                key = Key.F1 + number - 1;
            }
            else
            {
                foreach (var candidate in NavigationKeys)
                {
                    if (String.Equals(KeyName(candidate, false), name, StringComparison.OrdinalIgnoreCase) ||
                        String.Equals(KeyName(candidate, true), name, StringComparison.OrdinalIgnoreCase))
                    {
                        key = candidate;
                        break;
                    }
                }
            }
            return TryFromKeys(mods, key, out result);
        }

        internal string Serialize() { return Format(false); }

        private string Format(bool forDisplay)
        {
            var parts = new List<string>(4);
            if ((Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
            parts.Add(KeyName(MainKey, forDisplay));
            return String.Join(forDisplay ? " + " : "+", parts);
        }

        private static string KeyName(Key key, bool forDisplay)
        {
            if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
            switch (key)
            {
                case Key.Space: return forDisplay ? "空格" : "Space";
                case Key.Left: return forDisplay ? "←" : "Left";
                case Key.Right: return forDisplay ? "→" : "Right";
                case Key.Up: return forDisplay ? "↑" : "Up";
                case Key.Down: return forDisplay ? "↓" : "Down";
                case Key.PageUp: return "PageUp";
                case Key.PageDown: return "PageDown";
                default: return key.ToString();
            }
        }

        public bool Equals(Hotkey other)
        {
            return other != null && Modifiers == other.Modifiers && MainKey == other.MainKey;
        }

        public override bool Equals(object other) { return Equals(other as Hotkey); }
        public override int GetHashCode() { return ((int)Modifiers << 16) | (int)MainKey; }
    }
}
