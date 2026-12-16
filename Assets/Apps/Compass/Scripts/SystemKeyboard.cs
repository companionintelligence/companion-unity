using System;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// The system keyboard for one field at a time: the Horizon OS overlay keyboard on a Quest (Compass builds declare
    /// it), Android's on a phone. What was typed goes to the field's handler when the keyboard is closed with Done; Cancel
    /// or a lost focus drops it. A secret (a key) is typed with the keyboard's secure mode, so it is not shown as typed.
    /// </summary>
    internal sealed class SystemKeyboard
    {
        private TouchScreenKeyboard _keyboard;
        private Action<string> _done, _preview;
        private string _previous;
        private readonly Func<string, TouchScreenKeyboardType, bool, string, TouchScreenKeyboard> _open;

        internal SystemKeyboard(Func<string, TouchScreenKeyboardType, bool, string, TouchScreenKeyboard> open = null)
        {
            _open = open ?? OpenNative;
        }

        private static TouchScreenKeyboard OpenNative(string text, TouchScreenKeyboardType type, bool secure, string placeholder) =>
            IsSupported ? TouchScreenKeyboard.Open(text, type, false, false, secure, false, placeholder) : null;

        /// <summary>What is being typed ("position", "memory key"), or null when the keyboard is closed.</summary>
        public string Field { get; private set; }

        public bool IsOpen => _keyboard != null;

        /// <summary>False when this device has no system keyboard here (the Editor, a desktop build).</summary>
        public static bool IsSupported => TouchScreenKeyboard.isSupported;

        /// <summary>Opens the keyboard for <paramref name="field"/>; false (and nothing opened) where there is none.</summary>
        public bool Open(string field, string text, TouchScreenKeyboardType type, bool secure, string placeholder, Action<string> done, Action<string> preview = null)
        {
            Close();
            try
            {
                _keyboard = _open(text ?? string.Empty, type, secure, placeholder ?? string.Empty);
            }
            catch (Exception e) when (e is UnityException || e is InvalidOperationException || e is NotSupportedException)
            {
                // A platform may advertise support without an available keyboard. Never log the field contents.
                return false;
            }
            if (_keyboard == null) return false;
            _done = done;
            _preview = secure ? null : preview;
            _previous = _preview == null ? null : text;
            Field = field;
            return true;
        }

        /// <summary>Called every frame: hands the text over once the keyboard is done.</summary>
        public void Update()
        {
            if (_keyboard == null) return;
            switch (_keyboard.status)
            {
                case TouchScreenKeyboard.Status.Visible:
                    if (_preview != null && _keyboard.text != _previous)
                    {
                        _previous = _keyboard.text;
                        _preview(_previous);
                    }
                    break;
                case TouchScreenKeyboard.Status.Done:
                    string text = _keyboard.text;
                    Action<string> done = _done;
                    Close();
                    done?.Invoke(text);
                    break;
                case TouchScreenKeyboard.Status.Canceled:
                case TouchScreenKeyboard.Status.LostFocus:
                    Close();
                    break;
            }
        }

        public void Close()
        {
            _keyboard = null;
            _done = _preview = null;
            _previous = null;
            Field = null;
        }
    }
}
