using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor.Authoring
{
    // Local sources keep audition volume and lifecycle independent of Unity's global clip preview channel.
    public sealed class CombatPreviewAudio : IDisposable
    {
        sealed class Voice { public AudioSource source; public bool manual; public object owner; }
        readonly List<Voice> voices = new List<Voice>();
        readonly GameObject root;
        readonly AudioListener listener;
        bool paused;
        public int VoiceCount => voices.Count;
        public CombatPreviewAudio(Action<GameObject> addToPreview)
        {
            root = new GameObject("战斗工作台试听") { hideFlags = HideFlags.HideAndDontSave };
            addToPreview(root);
            listener = root.AddComponent<AudioListener>();
            EnsureListener();
        }
        void EnsureListener()
        {
            if (!listener) return;
            bool other = false;
            foreach (var item in UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
                if (item != listener && item.isActiveAndEnabled) { other = true; break; }
            listener.enabled = !other;
        }
        public void Play(AudioClip clip, float volume, bool manual = false, object owner = null)
        {
            if (!root || !clip || volume <= 0) return;
            EnsureListener();
            if (clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
            var go = new GameObject("试听 · " + clip.name) { hideFlags = HideFlags.HideAndDontSave };
            go.transform.SetParent(root.transform, false);
            var source = go.AddComponent<AudioSource>();
            source.playOnAwake = false; source.loop = false; source.clip = clip;
            source.volume = Mathf.Clamp01(volume); source.spatialBlend = 0; source.ignoreListenerPause = true;
            voices.Add(new Voice { source = source, manual = manual, owner = owner });
            source.Play();
            if (paused && !manual) source.Pause();
        }
        public void SetPaused(bool value)
        {
            if (paused == value) return;
            paused = value;
            foreach (var voice in voices)
                if (voice.source && !voice.manual)
                { if (value) voice.source.Pause(); else voice.source.UnPause(); }
        }
        public void Tick()
        {
            EnsureListener();
            for (int i = voices.Count - 1; i >= 0; i--)
            {
                var voice = voices[i];
                if (voice.source && (voice.source.isPlaying || paused && !voice.manual)) continue;
                if (voice.source) UnityEngine.Object.DestroyImmediate(voice.source.gameObject);
                voices.RemoveAt(i);
            }
        }
        public void Stop()
        {
            foreach (var voice in voices) if (voice.source)
            { voice.source.Stop(); UnityEngine.Object.DestroyImmediate(voice.source.gameObject); }
            voices.Clear();
        }
        public void StopManual()
        {
            for (int i = voices.Count - 1; i >= 0; i--) if (voices[i].manual)
            { if (voices[i].source) { voices[i].source.Stop(); UnityEngine.Object.DestroyImmediate(voices[i].source.gameObject); } voices.RemoveAt(i); }
        }
        public void StopOwner(object owner)
        {
            for (int i = voices.Count - 1; i >= 0; i--) if (ReferenceEquals(voices[i].owner, owner))
            { if (voices[i].source) { voices[i].source.Stop(); UnityEngine.Object.DestroyImmediate(voices[i].source.gameObject); } voices.RemoveAt(i); }
        }
        public void Dispose() { Stop(); if (root) UnityEngine.Object.DestroyImmediate(root); }
    }
}
