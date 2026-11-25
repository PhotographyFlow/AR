using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace GhostLap.EditorTools
{
    /// <summary>Manual racing-line editor: drag centerline points in the Scene view,
    /// then use the window buttons to re-run elevation / telemetry / ribbons.
    /// WARNING: running GhostLap/00 Build All re-traces the line and DISCARDS manual edits.</summary>
    public class GhostLapLineEditor : EditorWindow
    {
        static GhostLapLineEditor _win;
        int _selected = -1;
        bool _constrainY = true;   // drag in XZ, keep the baked height
        Vector3 _lastDragged;
        bool _dragging;
        Vector3[] _backup;         // state when the editor opened (for full restore)

        [MenuItem("GhostLap/Line Editor (manual)")]
        public static void Open()
        {
            _win = GetWindow<GhostLapLineEditor>("GhostLap Line Editor");
            _win.minSize = new Vector2(300, 320);
            FixSceneViewClipping();
        }

        /// <summary>The city is 2 km+ across; the Scene view's dynamic clipping pushes the
        /// near plane metres away when zoomed in, so close-up geometry vanishes. Pin a
        /// small near plane and a far plane large enough for the whole diorama.</summary>
        public static void FixSceneViewClipping()
        {
            int fixedCount = 0;
            foreach (var obj in SceneView.sceneViews)
            {
                var sv = obj as SceneView;
                if (sv == null) continue;
                var cs = sv.cameraSettings;
                cs.dynamicClip = false;
                cs.nearClip = 0.05f;
                cs.farClip = 10000f;
                sv.Repaint();
                fixedCount++;
            }
            Debug.Log($"[GhostLap] scene view clipping fixed on {fixedCount} view(s): near 0.05 / far 10000, dynamic off");
        }

        TrackCenterline Track()
        {
            return AssetDatabase.LoadAssetAtPath<TrackCenterline>(GhostLapTrackPipeline.CenterlineAsset);
        }

        void OnEnable()
        {
            SceneView.duringSceneGui += OnScene;
            var t = Track();
            if (t != null && t.points != null) _backup = (Vector3[])t.points.Clone();
        }

        void RestoreBackup()
        {
            var t = Track();
            if (t == null || _backup == null) return;
            Undo.RecordObject(t, "restore line");
            t.points = (Vector3[])_backup.Clone();
            EditorUtility.SetDirty(t);
            AssetDatabase.SaveAssets();
            _selected = -1;
        }

        void OnDisable()
        {
            SceneView.duringSceneGui -= OnScene;
        }

        void OnGUI()
        {
            var track = Track();
            if (track == null || track.points == null || track.points.Length == 0)
            {
                EditorGUILayout.HelpBox("TrackCenterline asset not found / empty.", MessageType.Error);
                return;
            }

            EditorGUILayout.HelpBox(
                "在 Scene 视图直接拖拽青色/黄色圆点修改赛车线（黄色=当前选中，红=发车点）。\n" +
                "改完依次点：烘焙高程 → 重算曲率 → 重算遥测 → 重建霓虹带。\n" +
                "注意：不要跑 00 Build All（会覆盖手改）。",
                MessageType.Info);

            _constrainY = EditorGUILayout.Toggle("拖拽锁定高度 (XZ only)", _constrainY);

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField($"点数: {track.points.Length}   选中: {(_selected >= 0 ? _selected.ToString() : "拖拽任意点后自动选中")}");
            _selected = EditorGUILayout.IntField("选中索引", Mathf.Clamp(_selected, -1, track.points.Length - 1));

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("选中点操作", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(_selected < 0))
                {
                    if (GUILayout.Button("插入点")) InsertAfter(_selected);
                    if (GUILayout.Button("删除点")) Delete(_selected);
                }
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Scene 视图", EditorStyles.boldLabel);
            if (GUILayout.Button("修复近裁剪（贴近时物体不显示）")) FixSceneViewClipping();

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("改完后重算", EditorStyles.boldLabel);
            if (GUILayout.Button("1) 烘焙高程 (04)")) GhostLapTrackPipeline.BakeElevation();
            if (GUILayout.Button("2) 重算曲率")) GhostLapTrackPipeline.RecomputeCenterlineDerived();
            if (GUILayout.Button("3) 重算遥测 (02)")) GhostLapTrackPipeline.BuildTelemetry();
            if (GUILayout.Button("4) 重建霓虹带 (05)")) GhostLapTrackPipeline.BuildRibbons();

            EditorGUILayout.Space(4);
            if (GUILayout.Button("恢复到打开编辑器时的状态"))
            {
                RestoreBackup();
                GhostLapTrackPipeline.BuildRibbons();
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox($"当前圈长 {track.totalLength:F0} m。手动编辑后曲率/遥测会自动适配。",
                MessageType.None);
        }

        void InsertAfter(int index)
        {
            var track = Track();
            var list = new List<Vector3>(track.points);
            int at = Mathf.Clamp(index, 0, list.Count - 1);
            var a = list[at];
            var b = list[(at + 1) % list.Count];
            var np = (a + b) * 0.5f;
            Undo.RecordObject(track, "insert point");
            list.Insert(at + 1, np);
            track.points = list.ToArray();
            ShiftDerivedIndices(at + 1, +1);
            _selected = at + 1;
            EditorUtility.SetDirty(track);
            AssetDatabase.SaveAssets();
        }

        void Delete(int index)
        {
            var track = Track();
            if (track.points.Length <= 64) return;
            var list = new List<Vector3>(track.points);
            Undo.RecordObject(track, "delete point");
            list.RemoveAt(Mathf.Clamp(index, 0, list.Count - 1));
            track.points = list.ToArray();
            ShiftDerivedIndices(index, -1);
            _selected = -1;
            EditorUtility.SetDirty(track);
            AssetDatabase.SaveAssets();
        }

        void ShiftDerivedIndices(int at, int delta)
        {
            var track = Track();
            if (track.startFinishIndex >= at) track.startFinishIndex += delta;
            if (track.cornerIndices != null)
                for (int i = 0; i < track.cornerIndices.Length; i++)
                    if (track.cornerIndices[i] >= at) track.cornerIndices[i] += delta;
        }

        void OnScene(SceneView sv)
        {
            var track = Track();
            if (track == null || track.points == null || track.points.Length == 0) return;
            var pts = track.points;
            int n = pts.Length;

            // loop polyline
            Handles.color = new Color(0.1f, 0.9f, 1f, 0.65f);
            var line = new Vector3[n + 1];
            for (int i = 0; i < n; i++) line[i] = pts[i];
            line[n] = pts[0];
            Handles.DrawPolyLine(line);

            // SF marker
            int sf = Mathf.Clamp(track.startFinishIndex, 0, n - 1);
            Handles.color = Color.red;
            Handles.DrawSolidDisc(pts[sf] + Vector3.up * 0.4f, Vector3.up, 3f);

            // draggable handles
            for (int i = 0; i < n; i++)
            {
                bool sel = i == _selected;
                float size = HandleUtility.GetHandleSize(pts[i]) * (sel ? 1.15f : 0.42f);
                Handles.color = sel ? Color.yellow
                    : (i == sf ? new Color(1f, 0.25f, 0.2f, 0.9f)
                    : new Color(0.1f, 0.9f, 1f, 0.8f));
                EditorGUI.BeginChangeCheck();
                var fmh_173_57_639309888764957625 = Quaternion.identity; var np = Handles.FreeMoveHandle(pts[i], size, Vector3.zero, Handles.SphereHandleCap);
                if (EditorGUI.EndChangeCheck())
                {
                    if (!_dragging) { Undo.RecordObject(track, "drag centerline point"); _dragging = true; }
                    var q = np;
                    if (_constrainY) q.y = pts[i].y;
                    pts[i] = q;
                    _selected = i;
                    _lastDragged = q;
                    EditorUtility.SetDirty(track);
                }
                if (i % 20 == 0)
                {
                    Handles.color = new Color(1f, 1f, 1f, 0.55f);
                    Handles.Label(pts[i] + Vector3.up * 1.2f, i.ToString());
                }
            }
            if (_dragging && Event.current.type == EventType.MouseUp)
            {
                _dragging = false;
                EditorUtility.SetDirty(track);
                AssetDatabase.SaveAssets();
                Repaint();
            }
        }
    }
}
