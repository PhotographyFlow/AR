using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
    /// <summary>Sequential VO playback with bilingual subtitle events (2D audio, documentary style).</summary>
    public class NarrationPlayer : MonoBehaviour
    {
        public AudioSource source;
        public System.Action<string, string> OnSubtitle;   // zh, en
        public System.Action OnSequenceDone;
        public bool Playing { get; private set; }

        readonly List<StringsData.Cue> queue = new List<StringsData.Cue>();
        int idx;
        Coroutine run;

        void Awake()
        {
            if (source == null) source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
        }

        public void PlayCues(IList<StringsData.Cue> cues, int startIdx = 0)
        {
            queue.Clear();
            if (cues != null) foreach (var c in cues) queue.Add(c);
            idx = Mathf.Clamp(startIdx, 0, queue.Count);
            if (run != null) StopCoroutine(run);
            run = StartCoroutine(Run());
        }

        public void StopAll()
        {
            if (run != null) StopCoroutine(run);
            run = null;
            if (source != null) source.Stop();
            Playing = false;
            OnSubtitle?.Invoke("", "");
        }

        /// <summary>Estimated total seconds for a cue list (VO length + 0.35 gap, silent fallback 2.5s).</summary>
        public float TotalIntroLength()
        {
            float t = 0f;
            foreach (var c in queue) t += (c.vo != null ? c.voLen + 0.35f : 2.5f);
            return t;
        }

        public float CurrentCueLength => queue.Count > 0 && idx < queue.Count && queue[idx].vo != null ? queue[idx].voLen : 2.5f;

        IEnumerator Run()
        {
            Playing = true;
            while (idx < queue.Count)
            {
                var cue = queue[idx];
                OnSubtitle?.Invoke(cue.zh, cue.en);
                if (cue.vo != null)
                {
                    source.clip = cue.vo;
                    source.Play();
                    yield return new WaitForSeconds(cue.voLen + 0.35f);
                    while (source.isPlaying) yield return null;
                }
                else yield return new WaitForSeconds(2.5f);  // silent fallback pacing
                idx++;
            }
            OnSubtitle?.Invoke("", "");
            Playing = false;
            OnSequenceDone?.Invoke();
        }
    }
}
