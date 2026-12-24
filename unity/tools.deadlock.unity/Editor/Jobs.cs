// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace DeadlockTools.Unity
{
    /// <summary>
    /// The main thread's side of the listener. It starts with the editor, takes one queued package at a time, and comes
    /// back on the same port with the same token after Unity reloads its scripts.
    /// </summary>
    [InitializeOnLoad]
    internal static class Jobs
    {
        // Kept by Unity until the editor closes, so they outlive a script reload.
        private const string PortKey = "DeadlockTools.Unity.Port";
        private const string TokenKey = "DeadlockTools.Unity.Token";

        private static Listener listener;

        static Jobs()
        {
            // No window, nobody to send to: builds, tests, and the helpers Unity starts to import in parallel.
            if (Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess())
            {
                return;
            }

            StartListening(Branding.ConnectionPath);
        }

        /// <summary>Also called by the tests, with a connection file of their own.</summary>
        internal static void StartListening(string connectionPath)
        {
            var token = SessionState.GetString(TokenKey, "");
            listener = new Listener(connectionPath, Info(), token.Length == 0 ? null : token);
            try
            {
                listener.Start(SessionState.GetInt(PortKey, 0));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Net.Sockets.SocketException)
            {
                Debug.LogWarning($"{Branding.ProductName}: cannot listen for the app: {e.Message}");
                listener.Stop();
                listener = null;
                return;
            }

            SessionState.SetInt(PortKey, listener.Port);
            SessionState.SetString(TokenKey, listener.Token);
            EditorApplication.update += Tick;
            EditorApplication.quitting += () => listener?.Stop();
            AssemblyReloadEvents.beforeAssemblyReload += () => listener?.Stop(keepFile: true);
        }

        private static EditorInfo Info()
        {
            var project = Path.GetDirectoryName(Application.dataPath);
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Jobs).Assembly);
            return new EditorInfo
            {
                PluginVersion = package?.version ?? "",
                EngineVersion = Application.unityVersion,
                Project = Path.GetFileName(project),
                ProjectFile = Path.GetFullPath(project),
            };
        }

        private static void Tick()
        {
            // An import shows a progress window, and that window ticks the editor again.
            if (listener == null || listener.Busy || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return;
            }

            var job = listener.Take();
            if (job == null)
            {
                return;
            }

            listener.Busy = true;
            try
            {
                job.Finish(HeroImport.Run(job.Package, job.Destination));
                Show(job.State["prefab"] as string);
            }
            catch (ImportException e)
            {
                job.Fail(e.Message);
            }
            catch (Exception e) // one bad package must never stop the listener
            {
                Debug.LogException(e);
                job.Fail($"{e.GetType().Name}: {e.Message}");
            }
            finally
            {
                listener.Busy = false;
            }
        }

        /// <summary>Points the Project window at the hero.</summary>
        private static void Show(string prefab)
        {
            if (Application.isBatchMode)
            {
                return;
            }

            var hero = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
            Selection.activeObject = hero;
            EditorGUIUtility.PingObject(hero);
        }
    }
}
