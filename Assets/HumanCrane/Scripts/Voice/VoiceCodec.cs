using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// IMA ADPCM: 4 bits per sample (4:1 versus 16-bit PCM). At 16 kHz that is 8 KB/s per talking player.
    /// Cheap, dependency free and loss tolerant: every network packet carries the encoder state it starts from,
    /// so a dropped packet never corrupts the packets after it.
    /// </summary>
    public static class ImaAdpcm
    {
        public struct State
        {
            public short Predictor;
            public byte Index;
        }

        public const int MaxIndex = 88;

        static readonly int[] IndexTable = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };

        static readonly int[] StepTable =
        {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
            107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724,
            796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026,
            4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500,
            20350, 22385, 24623, 27086, 29794, 32767
        };

        public static int EncodedSize(int sampleCount) => (sampleCount + 1) >> 1;

        /// <summary>Encodes samples in -1..1. Advances <paramref name="state"/>. Returns the number of bytes written.</summary>
        public static int Encode(float[] samples, int offset, int count, ref State state, byte[] output, int outputOffset)
        {
            int predictor = state.Predictor;
            int index = state.Index;
            int o = outputOffset;

            for (int i = 0; i < count; i++)
            {
                float f = samples[offset + i];
                int sample = (int)((f > 1f ? 1f : f < -1f ? -1f : f) * 32767f);

                int step = StepTable[index];
                int diff = sample - predictor;
                int nibble = 0;
                if (diff < 0)
                {
                    nibble = 8;
                    diff = -diff;
                }

                // Same arithmetic as the decoder so encoder and decoder predictors never drift apart.
                int delta = step >> 3;
                if (diff >= step) { nibble |= 4; diff -= step; delta += step; }
                step >>= 1;
                if (diff >= step) { nibble |= 2; diff -= step; delta += step; }
                step >>= 1;
                if (diff >= step) { nibble |= 1; delta += step; }

                predictor += (nibble & 8) != 0 ? -delta : delta;
                if (predictor > short.MaxValue) predictor = short.MaxValue;
                else if (predictor < short.MinValue) predictor = short.MinValue;

                index += IndexTable[nibble];
                if (index < 0) index = 0;
                else if (index > MaxIndex) index = MaxIndex;

                if ((i & 1) == 0) output[o] = (byte)nibble;
                else output[o++] |= (byte)(nibble << 4);
            }
            if ((count & 1) != 0) o++;

            state.Predictor = (short)predictor;
            state.Index = (byte)index;
            return o - outputOffset;
        }

        /// <summary>Decodes <paramref name="sampleCount"/> samples (-1..1) starting from <paramref name="state"/>.</summary>
        public static void Decode(byte[] input, int inputOffset, int sampleCount, State state, float[] output, int outputOffset)
        {
            int predictor = state.Predictor;
            int index = Mathf.Clamp(state.Index, 0, MaxIndex);

            for (int i = 0; i < sampleCount; i++)
            {
                int b = input[inputOffset + (i >> 1)];
                int nibble = (i & 1) == 0 ? b & 0x0F : b >> 4;

                int step = StepTable[index];
                int delta = step >> 3;
                if ((nibble & 4) != 0) delta += step;
                if ((nibble & 2) != 0) delta += step >> 1;
                if ((nibble & 1) != 0) delta += step >> 2;

                predictor += (nibble & 8) != 0 ? -delta : delta;
                if (predictor > short.MaxValue) predictor = short.MaxValue;
                else if (predictor < short.MinValue) predictor = short.MinValue;

                index += IndexTable[nibble];
                if (index < 0) index = 0;
                else if (index > MaxIndex) index = MaxIndex;

                output[outputOffset + i] = predictor / 32768f;
            }
        }
    }

    /// <summary>RBJ-cookbook biquad filter (transposed direct form II). A class so its state is never copied by accident.</summary>
    public sealed class Biquad
    {
        readonly float b0, b1, b2, a1, a2;
        float z1, z2;

        Biquad(float b0, float b1, float b2, float a0, float a1, float a2)
        {
            this.b0 = b0 / a0;
            this.b1 = b1 / a0;
            this.b2 = b2 / a0;
            this.a1 = a1 / a0;
            this.a2 = a2 / a0;
        }

        public static Biquad LowPass(float sampleRate, float cutoff, float q = 0.7071f)
        {
            float w0 = 2f * Mathf.PI * Mathf.Min(cutoff, sampleRate * 0.45f) / sampleRate;
            float cos = Mathf.Cos(w0);
            float alpha = Mathf.Sin(w0) / (2f * q);
            return new Biquad((1f - cos) * 0.5f, 1f - cos, (1f - cos) * 0.5f, 1f + alpha, -2f * cos, 1f - alpha);
        }

        public static Biquad HighPass(float sampleRate, float cutoff, float q = 0.7071f)
        {
            float w0 = 2f * Mathf.PI * Mathf.Min(cutoff, sampleRate * 0.45f) / sampleRate;
            float cos = Mathf.Cos(w0);
            float alpha = Mathf.Sin(w0) / (2f * q);
            return new Biquad((1f + cos) * 0.5f, -(1f + cos), (1f + cos) * 0.5f, 1f + alpha, -2f * cos, 1f - alpha);
        }

        public float Process(float x)
        {
            float y = b0 * x + z1;
            z1 = b1 * x - a1 * y + z2;
            z2 = b2 * x - a2 * y;
            return y;
        }

        public void Reset()
        {
            z1 = 0f;
            z2 = 0f;
        }
    }
}
