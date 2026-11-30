using System;
using System.Collections.Generic;

namespace Illogic
{
    // Automatic input level: keeps your voice's peaks out of the red by moving the microphone's own
    // level, the one in Windows' Sound settings. A level that's too loud is cut at once. One that's
    // too quiet is raised slowly, and only while someone is talking, so room noise is never turned
    // up. This is the logic only. The app feeds it about ten times a second, so it can be tested.
    sealed class AutoLevel
    {
        public const float HotDb = -3;          // a peak at or above this is too loud
        public const float QuietDb = -15;       // speech whose loudest peak stays below this is too quiet
        const float AimDb = -10;                // where a cut puts the peak that caused it
        const float SpeechDb = 15;              // how far above the room noise counts as talking
        const double Window = 4, RaiseEvery = 3, HoldAfterCut = 6;   // seconds

        readonly Queue<KeyValuePair<double, float>> speech = new Queue<KeyValuePair<double, float>>();
        float floor = float.MaxValue;           // the room noise's level, roughly
        double lastCut = double.MinValue, lastRaise = double.MinValue;

        // now: seconds on any steady clock. peakDb: the input's largest peak since the last call, in
        // dBFS. clipped: whether it reached full scale. Returns how many dB to change the level by, or 0.
        public float Update(double now, float peakDb, bool clipped)
        {
            if (clipped || peakDb >= HotDb)
            {
                lastCut = now;
                speech.Clear();
                // A clipped peak's real size is unknown, so cut a fixed amount.
                return clipped ? -6 : -Math.Max(3, Math.Min(10, peakDb - AimDb));
            }
            floor = Math.Min(peakDb, floor + 0.05f);    // drops to quiet moments at once, rises 0.5 dB a second
            if (peakDb > floor + SpeechDb) speech.Enqueue(new KeyValuePair<double, float>(now, peakDb));
            while (speech.Count > 0 && speech.Peek().Key < now - Window) speech.Dequeue();

            // Raise only after enough talking (8 blocks: almost a second in the last 4 s), never soon
            // after a cut, and in small steps.
            if (now - lastCut < HoldAfterCut || now - lastRaise < RaiseEvery || speech.Count < 8) return 0;
            float loudest = float.MinValue;
            foreach (var kv in speech) loudest = Math.Max(loudest, kv.Value);
            if (loudest >= QuietDb) return 0;
            lastRaise = now;
            return 2;
        }

        // The level was changed by delta dB, so what was measured before now reads that much differently.
        public void Shift(float delta)
        {
            floor += delta;
            int n = speech.Count;
            for (int i = 0; i < n; i++)
            {
                var kv = speech.Dequeue();
                speech.Enqueue(new KeyValuePair<double, float>(kv.Key, kv.Value + delta));
            }
        }
    }
}
