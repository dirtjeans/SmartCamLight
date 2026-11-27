using System;

namespace Illogic
{
    // A test recording made ready to play: the audio, with or without the voice effects, plus the
    // meter readings for every 1/30 s so the meters can follow along during playback.
    sealed class TestClip
    {
        public const int Block = Audio.Rate / 30;
        public float[] Samples;
        public float[] InDb, OutDb, CompDb, DeEssDb;

        // With p == null the clip plays as recorded.
        public static TestClip Make(float[] recording, VoiceParams p)
        {
            var c = new TestClip();
            c.Samples = (float[])recording.Clone();
            int blocks = (c.Samples.Length + Block - 1) / Block;
            c.InDb = new float[blocks]; c.OutDb = new float[blocks]; c.CompDb = new float[blocks]; c.DeEssDb = new float[blocks];
            VoiceChain chain = p == null ? null : new VoiceChain(p);
            for (int i = 0; i < blocks; i++)
            {
                int at = i * Block, n = Math.Min(Block, c.Samples.Length - at);
                c.InDb[i] = VoiceEngine.ToDb(VoiceEngine.Peak(c.Samples, at, n));
                if (chain != null)
                {
                    chain.Process(c.Samples, at, n);
                    chain.TakeReduction(out c.CompDb[i], out c.DeEssDb[i]);
                }
                c.OutDb[i] = VoiceEngine.ToDb(VoiceEngine.Peak(c.Samples, at, n));
            }
            return c;
        }
    }
}
