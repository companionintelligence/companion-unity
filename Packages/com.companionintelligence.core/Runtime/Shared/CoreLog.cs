using System;

namespace Companion.Core
{
    /// <summary>
    /// Logging for engine-free code. The default writes nothing; the engine assembly routes it to Unity's console at
    /// start-up, and a .NET harness can point it at its own output.
    /// </summary>
    public static class CoreLog
    {
        private static Action<string> s_info = _ => { };
        private static Action<string> s_warning = _ => { };

        public static Action<string> InfoWriter
        {
            get => s_info;
            set => s_info = value ?? (_ => { });
        }

        public static Action<string> WarningWriter
        {
            get => s_warning;
            set => s_warning = value ?? (_ => { });
        }

        public static void Info(string message) => s_info(message);
        public static void Warning(string message) => s_warning(message);
    }
}
