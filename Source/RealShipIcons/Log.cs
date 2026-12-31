namespace RealShipIcons
{
    internal static class Log
    {
        private const string Prefix = "[RealShipIcons] ";

        /// <summary>Set from the EXTRA_VESSEL_TYPES_SETTINGS config node (debug = true).</summary>
        public static bool Verbose;

        public static void Info(string msg) { UnityEngine.Debug.Log(Prefix + msg); }
        public static void Warn(string msg) { UnityEngine.Debug.LogWarning(Prefix + msg); }
        public static void Error(string msg) { UnityEngine.Debug.LogError(Prefix + msg); }
        public static void Dbg(string msg) { if (Verbose) UnityEngine.Debug.Log(Prefix + "(debug) " + msg); }
    }
}
