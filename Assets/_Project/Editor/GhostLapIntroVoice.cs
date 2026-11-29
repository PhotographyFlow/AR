using System.IO;
using UnityEditor;
using UnityEngine;

namespace GhostLap.EditorTools
{
    /// <summary>The working copy of the opening narration lives at sound/tts/intro.wav — OUTSIDE
    /// Assets, so Unity never imports it. This keeps the playable copy at
    /// Assets/_Project/Resources/intro_full.wav in sync automatically when the source is newer,
    /// and exposes a manual menu item. (Replacing only the source used to silently do nothing.)</summary>
    [InitializeOnLoad]
    public static class GhostLapIntroVoice
    {
        const string DestAsset = "Assets/_Project/Resources/intro_full.wav";

        static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;
        static string SourcePath => Path.Combine(ProjectRoot, "sound/tts/intro.wav");
        static string DestPath => Path.Combine(ProjectRoot, DestAsset.Replace('/', Path.DirectorySeparatorChar));

        static GhostLapIntroVoice()
        {
            EditorApplication.delayCall += AutoSyncIfNewer;
        }

        [MenuItem("GhostLap/Sync Intro VO (sound/tts/intro.wav)")]
        public static void SyncNow()
        {
            if (!File.Exists(SourcePath))
            {
                Debug.LogError("[GhostLap] intro VO source missing: " + SourcePath);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(DestPath));
            File.Copy(SourcePath, DestPath, true);
            AssetDatabase.ImportAsset(DestAsset, ImportAssetOptions.ForceUpdate);
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(DestAsset);
            float len = clip != null ? clip.length : 0f;
            Debug.Log($"[GhostLap] intro VO synced → {DestAsset} ({len:F2}s). " +
                      (len > 0.1f ? "If the duration changed a lot, re-time the subtitle vo_len values." : ""));
        }

        static void AutoSyncIfNewer()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!File.Exists(SourcePath) || !File.Exists(DestPath)) return;
            if (File.GetLastWriteTimeUtc(SourcePath) <= File.GetLastWriteTimeUtc(DestPath)) return;
            SyncNow();
        }
    }
}
