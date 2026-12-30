using System;
using System.IO;

namespace GTJDrumMobile.Services
{
    /// <summary>
    /// Decodificador PCM WAV leve (16-bit, 24-bit, 32-bit int e 32-bit float)
    /// que converte para stereo intercalado 16-bit em 44100 Hz.
    /// </summary>
    public static class WavLoader
    {
        public const int SampleRateAlvo = 44100;

        public static short[] CarregarComoStereo16(Stream stream, int sampleRateAlvo = SampleRateAlvo)
        {
            using var br = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);

            if (stream.Length < 44)
                throw new InvalidDataException("Arquivo WAV inválido (muito curto).");

            string riff = new string(br.ReadChars(4));
            br.ReadUInt32(); // tamanho total
            string wave = new string(br.ReadChars(4));

            if (riff != "RIFF" || wave != "WAVE")
                throw new InvalidDataException("Arquivo não é um WAV RIFF válido.");

            int audioFormat = 0;
            int channels = 0;
            int sampleRate = 0;
            int bitsPerSample = 0;
            byte[]? rawData = null;

            while (stream.Position + 8 <= stream.Length)
            {
                string chunkId = new string(br.ReadChars(4));
                uint chunkSize = br.ReadUInt32();
                long proximo = stream.Position + chunkSize + (chunkSize & 1);

                if (chunkId == "fmt " && chunkSize >= 16)
                {
                    audioFormat = br.ReadUInt16();
                    channels = br.ReadUInt16();
                    sampleRate = (int)br.ReadUInt32();
                    br.ReadUInt32(); // byteRate
                    br.ReadUInt16(); // blockAlign
                    bitsPerSample = br.ReadUInt16();

                    // Suporta WAVE_FORMAT_EXTENSIBLE (0xFFFE)
                    if (audioFormat == 0xFFFE && chunkSize >= 40)
                    {
                        br.ReadUInt16(); // cbSize
                        br.ReadUInt16(); // validBitsPerSample
                        br.ReadUInt32(); // channelMask
                        audioFormat = br.ReadUInt16(); // SubFormat GUID primeiros 2 bytes (1=PCM, 3=Float)
                    }
                }
                else if (chunkId == "data")
                {
                    long disponivel = Math.Min(chunkSize, stream.Length - stream.Position);
                    rawData = br.ReadBytes((int)disponivel);
                    break;
                }

                if (proximo > stream.Length)
                    break;

                stream.Position = proximo;
            }

            if (rawData == null || channels <= 0 || sampleRate <= 0 || bitsPerSample <= 0)
                throw new InvalidDataException("Cabeçalho WAV incompleto ou sem dados de áudio.");

            int bytesPerSample = bitsPerSample / 8;
            int frameSize = bytesPerSample * channels;
            if (frameSize <= 0)
                throw new InvalidDataException("Formato WAV inválido.");

            int totalFrames = rawData.Length / frameSize;
            short[] stereo = new short[totalFrames * 2];

            if (audioFormat == 1 && bitsPerSample == 16)
            {
                if (channels == 2)
                {
                    Buffer.BlockCopy(rawData, 0, stereo, 0, totalFrames * 4);
                }
                else
                {
                    for (int f = 0; f < totalFrames; f++)
                    {
                        short s = BitConverter.ToInt16(rawData, f * frameSize);
                        stereo[f * 2] = s;
                        stereo[f * 2 + 1] = s;
                    }
                }
            }
            else if (audioFormat == 1 && bitsPerSample == 24)
            {
                for (int f = 0; f < totalFrames; f++)
                {
                    int off = f * frameSize;
                    // 24-bit little-endian: pega os 16 bits mais significativos
                    short l = (short)((rawData[off + 1] & 0xFF) | (rawData[off + 2] << 8));
                    short r = channels >= 2
                        ? (short)((rawData[off + 4] & 0xFF) | (rawData[off + 5] << 8))
                        : l;
                    stereo[f * 2] = l;
                    stereo[f * 2 + 1] = r;
                }
            }
            else if (audioFormat == 1 && bitsPerSample == 32)
            {
                for (int f = 0; f < totalFrames; f++)
                {
                    int off = f * frameSize;
                    short l = (short)(BitConverter.ToInt32(rawData, off) >> 16);
                    short r = channels >= 2
                        ? (short)(BitConverter.ToInt32(rawData, off + 4) >> 16)
                        : l;
                    stereo[f * 2] = l;
                    stereo[f * 2 + 1] = r;
                }
            }
            else if (audioFormat == 3 && bitsPerSample == 32)
            {
                for (int f = 0; f < totalFrames; f++)
                {
                    int off = f * frameSize;
                    float fl = Math.Clamp(BitConverter.ToSingle(rawData, off), -1f, 1f);
                    float fr = channels >= 2
                        ? Math.Clamp(BitConverter.ToSingle(rawData, off + 4), -1f, 1f)
                        : fl;
                    stereo[f * 2] = (short)(fl * 32767f);
                    stereo[f * 2 + 1] = (short)(fr * 32767f);
                }
            }
            else if (audioFormat == 1 && bitsPerSample == 8)
            {
                for (int f = 0; f < totalFrames; f++)
                {
                    int off = f * frameSize;
                    short l = (short)((rawData[off] - 128) << 8);
                    short r = channels >= 2
                        ? (short)((rawData[off + 1] - 128) << 8)
                        : l;
                    stereo[f * 2] = l;
                    stereo[f * 2 + 1] = r;
                }
            }
            else
            {
                throw new NotSupportedException(
                    $"Formato WAV não suportado: fmt={audioFormat}, {bitsPerSample}-bit, {channels}ch.");
            }

            if (sampleRate != sampleRateAlvo && totalFrames > 1)
            {
                stereo = ReamostrarLinear(stereo, totalFrames, sampleRate, sampleRateAlvo);
            }

            return stereo;
        }

        private static short[] ReamostrarLinear(short[] origem, int framesOrigem, int taxaOrigem, int taxaDestino)
        {
            double ratio = (double)taxaOrigem / taxaDestino;
            int framesDestino = (int)(framesOrigem / ratio);
            if (framesDestino <= 0)
                return origem;

            short[] destino = new short[framesDestino * 2];
            int maxIdx = framesOrigem - 1;

            for (int i = 0; i < framesDestino; i++)
            {
                double pos = i * ratio;
                int i0 = (int)pos;
                int i1 = i0 < maxIdx ? i0 + 1 : maxIdx;
                float frac = (float)(pos - i0);

                float l0 = origem[i0 * 2];
                float l1 = origem[i1 * 2];
                float r0 = origem[i0 * 2 + 1];
                float r1 = origem[i1 * 2 + 1];

                destino[i * 2] = (short)(l0 + (l1 - l0) * frac);
                destino[i * 2 + 1] = (short)(r0 + (r1 - r0) * frac);
            }

            return destino;
        }
    }
}
