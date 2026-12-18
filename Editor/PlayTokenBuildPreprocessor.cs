using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.PackageManager;
using UnityEngine;

[assembly: InternalsVisibleTo("PlayToken.Tests.EditMode")]

namespace PlayTokenSdk
{
    internal sealed class PlayTokenBuildPreprocessor : IPreprocessBuildWithReport
    {
        const string SdkPackage = "com.playtoken.sdk";
        const string TestKeyPrefix = "pt_pk_test_";
        const string LiveKeyPrefix = "pt_pk_live_";
        const int MaxTestKeyFiles = 5;
        const long MaxScannedBytes = 4 * 1024 * 1024;
        const string SettingsPath = PlayTokenConnectWindow.SettingsPath;

        static readonly HashSet<string> ScannedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".unity", ".prefab", ".asset", ".json", ".txt",
        };

        static readonly Regex CommentsAndLiterals = new Regex(
            @"//[^\r\n]*|/\*[\s\S]*?\*/|(?:\$?@|@\$)""(?:[^""]|"""")*""|\$?""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\\r\n])*'");
        static readonly Regex InitCall = new Regex(@"(?<![\w@])@?PlayToken\s*\.\s*@?Init\s*\(");

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            var projectPath = Path.GetDirectoryName(Application.dataPath);
            var packages = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
                .Where(package => package.name != SdkPackage && (package.source == PackageSource.Embedded || package.source == PackageSource.Local))
                .Select(package => package.resolvedPath);
            var callsInit = CallsInit(projectPath, packages);
            if (WriteAutoStart(projectPath, !callsInit))
                AssetDatabase.ImportAsset(SettingsPath, ImportAssetOptions.ForceSynchronousImport);

            var development = (report.summary.options & BuildOptions.Development) != 0;
            foreach (var warning in GetWarnings(projectPath, development, callsInit))
                Debug.LogWarning(warning);
        }

        internal static bool CallsInit(string projectPath, IEnumerable<string> packagePaths = null)
        {
            var roots = new[] { Path.Combine(projectPath, "Assets") }.Concat(packagePaths ?? Array.Empty<string>());
            return roots.SelectMany(FilesUnder).Any(file =>
                string.Equals(Path.GetExtension(file), ".cs", StringComparison.OrdinalIgnoreCase) &&
                InitCall.IsMatch(CommentsAndLiterals.Replace(File.ReadAllText(file), " ")));
        }

        internal static bool WriteAutoStart(string projectPath, bool autoStart)
        {
            var path = Path.Combine(projectPath, SettingsPath);
            if (!File.Exists(path)) return false;
            var settings = ReadSettings(path);
            if (settings == null || settings.autoStart == autoStart) return false;
            settings.autoStart = autoStart;
            File.WriteAllText(path, JsonUtility.ToJson(settings, true));
            return true;
        }

        internal static IEnumerable<string> GetWarnings(string projectPath, bool development, bool? callsInit = null)
        {
            if (development) yield break;

            var autoStart = !(callsInit ?? CallsInit(projectPath));
            var settingsPath = Path.Combine(projectPath, SettingsPath);
            var settingsExist = File.Exists(settingsPath);
            var testKeyFiles = 0;
            if (settingsExist)
            {
                var liveKey = ReadSettings(settingsPath)?.livePublishableKey;
                if (string.IsNullOrEmpty(liveKey))
                {
                    if (autoStart)
                        yield return "PlayToken: this release build has no Live key, so PlayToken will not start in it. Open Window > PlayToken and click Connect again to save the Live key.";
                }
                else if (!liveKey.StartsWith(LiveKeyPrefix, StringComparison.Ordinal))
                {
                    testKeyFiles++;
                    yield return TestKeyWarning(SettingsPath);
                }
            }

            var foundLiveKey = false;
            var assets = FilesUnder(Path.Combine(projectPath, "Assets"))
                .Where(file => ScannedExtensions.Contains(Path.GetExtension(file)))
                .OrderBy(file => file, StringComparer.Ordinal);
            foreach (var file in assets)
            {
                var relativePath = Path.GetRelativePath(projectPath, file).Replace('\\', '/');
                if (relativePath == SettingsPath || new FileInfo(file).Length > MaxScannedBytes) continue;
                var contents = File.ReadAllText(file);

                if (!settingsExist && contents.Contains(LiveKeyPrefix)) foundLiveKey = true;
                if (!contents.Contains(TestKeyPrefix)) continue;
                if (testKeyFiles++ < MaxTestKeyFiles) yield return TestKeyWarning(relativePath);
            }

            if (testKeyFiles > MaxTestKeyFiles)
                yield return "PlayToken: this release build contains Test keys in the listed files and " + (testKeyFiles - MaxTestKeyFiles) + " more.";
            if (!settingsExist && !foundLiveKey && autoStart)
                yield return "PlayToken is not connected; open Window > PlayToken and click Connect PlayToken to save a Live key for this release build.";
        }

        static PlayTokenSettings ReadSettings(string path)
        {
            try { return JsonUtility.FromJson<PlayTokenSettings>(File.ReadAllText(path)); }
            catch (Exception) { return null; }
        }

        static IEnumerable<string> FilesUnder(string root) =>
            Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) : Array.Empty<string>();

        static string TestKeyWarning(string path) =>
            "PlayToken: this release build contains a Test key (pt_pk_test_...) in " + path +
            ". Players' events would go to Test. Use the Live key from Studio > Keys or connect again in Window > PlayToken.";
    }
}
