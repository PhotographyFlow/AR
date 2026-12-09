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
        float _fullLen;      // >0 while a single continuous intro clip is playing

        void Awake()
        {
            if (source == null) source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
        }

        public void PlayCues(IList<StringsData.Cue> cues, int startIdx = 0)
        {
            _fullLen = 0f;
            queue.Clear();
            if (cues != null) foreach (var c in cues) queue.Add(c);
            idx = Mathf.Clamp(startIdx, 0, queue.Count);
            if (run != null) StopCoroutine(run);
            run = StartCoroutine(Run());
        }

        /// <summary>Play ONE continuous intro recording while still stepping through the
        /// per-cue bilingual subtitles. Segment durations are distributed over the clip
        /// length using the original per-cue VO lengths as weights (text length as
        /// fallback), so subtitle changes stay roughly in sync with the narration.</summary>
        public void PlayIntroFull(IList<StringsData.Cue> cues, AudioClip clip)
        {
            queue.Clear();
            if (cues != null) foreach (var c in cues) queue.Add(c);
            idx = 0;
            _fullLen = clip != null ? clip.length : 0f;
            if (run != null) StopCoroutine(run);
            run = StartCoroutine(RunFull(clip));
        }

        public void StopAll()
        {
            if (run != null) StopCoroutine(run);
            run = null;
            _fullLen = 0f;
            if (source != null) source.Stop();
            Playing = false;
            OnSubtitle?.Invoke("", "");
        }

        /// <summary>Play a standalone narration clip (e.g. corner-card VO) without driving
        /// the shared subtitle strip.</summary>
        public void PlayClipOnly(AudioClip clip)
        {
            if (run != null) StopCoroutine(run);
            run = null;
            _fullLen = 0f;
            OnSubtitle?.Invoke("", "");
            if (clip == null)
            {
                if (source != null) source.Stop();
                Playing = false;
                return;
            }
            run = StartCoroutine(RunSingleClip(clip));
        }

        IEnumerator RunSingleClip(AudioClip clip)
        {
            Playing = true;
            if (source != null)
            {
                source.clip = clip;
                source.Play();
                while (source.isPlaying) yield return null;
            }
            Playing = false;
            run = null;
        }

        /// <summary>Estimated total seconds for a cue list (VO length + 0.35 gap, silent fallback 2.5s).</summary>
        public float TotalIntroLength()
        {
            if (_fullLen > 0.5f) return _fullLen;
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

        IEnumerator RunFull(AudioClip clip)
        {
            if (clip == null) yield break;
            Playing = true;
            source.clip = clip;
            source.Play();

            float total = Mathf.Max(0.1f, clip.length);
            int n = queue.Count;
            var w = new float[n];
            float sum = 0f;
            for (int i = 0; i < n; i++)
            {
                w[i] = queue[i].voLen > 0.1f
                    ? queue[i].voLen
                    : Mathf.Max(1f, (queue[i].zh ?? string.Empty).Length);
                sum += w[i];
            }
            if (sum <= 0f) sum = 1f;

            for (int i = 0; i < n; i++)
            {
                OnSubtitle?.Invoke(queue[i].zh, queue[i].en);
                float dur = total * (w[i] / sum);
                float t = 0f;
                while (t < dur && source.isPlaying) { t += Time.deltaTime; yield return null; }
            }
            while (source.isPlaying) yield return null;

            OnSubtitle?.Invoke("", "");
            Playing = false;
            _fullLen = 0f;
            OnSequenceDone?.Invoke();
        }
    }
}
