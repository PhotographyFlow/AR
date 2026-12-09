using System;
using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
    /// <summary>All bilingual copy + VO wiring, imported from Tools/Content/strings.json by the editor pipeline.</summary>
    [CreateAssetMenu(fileName = "StringsData", menuName = "GhostLap/Strings Data")]
    public class StringsData : ScriptableObject
    {
        [Serializable] public class Cue { public string id; public string zh; public string en; public AudioClip vo; public float voLen; }
        // beaconForwardMeters: optional nudge along the racing direction for the Overview beacon
        // anchor (e.g. a corner whose curvature-detection index sits before the visible bend).
        [Serializable] public class Corner { public string id; public int order; public string nameZh; public string nameEn; public string namePt; public string blurbZh; public string blurbEn; public bool theater; public float beaconForwardMeters; public AudioClip vo; }
        [Serializable] public class Beat { public string id; public string zh; public string en; public AudioClip vo; public float voLen; }
        [Serializable] public class Aftermath { public string titleZh; public string titleEn; public string[] linesZh; public string[] linesEn; }
        [Serializable] public class Station { public string id; public string nameZh; public string nameEn; public string descZh; public string descEn; }
        [Serializable] public class Str { public string key; public string zh; public string en; }

        public string titleZh = "幽灵圈速", titleEn = "Ghost Lap", subtitleZh = "东望洋传奇", subtitleEn = "Legends of the Guia";
        public Cue[] intro = Array.Empty<Cue>();
        public Corner[] corners = Array.Empty<Corner>();
        public Beat[] lisboaBeats = Array.Empty<Beat>();
        public Aftermath aftermath = new Aftermath();
        public string[] factTagsZh = Array.Empty<string>(), factTagsEn = Array.Empty<string>();
        public string lisboaCardZh = "", lisboaCardEn = "";
        public Station[] guide = Array.Empty<Station>();
        public Str[] ui = Array.Empty<Str>();

        Dictionary<string, Str> uiMap;
        public string Ui(string key, bool en)
        {
            if (uiMap == null)
            {
                uiMap = new Dictionary<string, Str>();
                foreach (var s in ui) uiMap[s.key] = s;
            }
            if (uiMap.TryGetValue(key, out var v)) return en ? v.en : v.zh;
            return key;
        }

        public Corner GetTheaterCorner()
        {
            foreach (var c in corners) if (c.theater) return c;
            return null;
        }
    }
}
