// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.IO;

namespace DeadlockTools.Unity
{
    /// <summary>
    /// Names shared with the app. They must match Directory.Build.props (UnityTests in the app's tests checks this), so
    /// a rename stays a small edit.
    /// </summary>
    internal static class Branding
    {
        public const string ProductName = "Deadlock Tools";
        public const string DataFolderName = "DeadlockTools";
        public const string PackageName = "tools.deadlock.unity";

        /// <summary>The file the listener writes so the app can find it: port and token.</summary>
        public const string ConnectionFileName = "unity.json";

        /// <summary>A hero in the project: see HeroFile.</summary>
        public const string HeroExtension = "deadlockhero";

        /// <summary>The app's data folder: %LOCALAPPDATA%\DeadlockTools, as Branding.DataFolder in the app.</summary>
        public static string ConnectionPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName, ConnectionFileName);
    }
}
