using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace GTJDrumMobile.Services
{
    public class BpmDetectionResult
    {
        public bool Ok { get; set; }
        public int Bpm { get; set; } = 120;
        public int OffsetMs { get; set; } = 0;
        public double Confianca { get; set; } = 0;
        public string Mensagem { get; set; } = string.Empty;
    }

    /// <summary>
    /// Analisador leve de BPM e alinhamento de batida (onset strength + autocorrelação)
    /// operando diretamente sobre IPlayAlongStreamSource em thread de segundo plano.
    /// </summary>
    public static class BpmDetector
    {
        public static async Task<BpmDetectionResult> DetectarAsync(IPlayAlongStreamSource source)
        {
            return await Task.Run(() => Detectar(source));
        }

        private static BpmDetectionResult Detectar(IPlayAlongStreamSource source)
        {
            try
            {
                int sr = source.SampleRate;
                long totalFrames = source.TotalFrames;
                if (sr <= 0 || totalFrames < sr * 4L)
                {
                    return new BpmDetectionResult
                    {
                        Ok = false,
                        Mensagem = "Áudio muito curto para detectar andamento."
                    };
                }

                // Analisa até 35s na região central da música (evita introdução sem bateria/fade-in).
                double durSeg = totalFrames / (double)sr;
                double inicioSeg = durSeg > 70.0 ? 25.0 : Math.Max(0.0, (durSeg - 35.0) * 0.4);
                double maxJanelaSeg = Math.Min(35.0, Math.Max(10.0, durSeg - inicioSeg));

                long startFrame = (long)(inicioSeg * sr);
                long framesAlvo = (long)(maxJanelaSeg * sr);

                if (startFrame > 0)
                    source.SeekToFrame(startFrame);

                // Hop de ~10 ms (100 quadros por segundo = resolução fina de BPM e fase)
                int hopFrames = Math.Max(64, sr / 100);
                double hopRate = sr / (double)hopFrames;
                int hopBytes = hopFrames * 4;
                byte[] buf = new byte[hopBytes];

                var energies = new List<float>((int)(framesAlvo / hopFrames) + 16);
                long lidosFrames = 0;

                while (lidosFrames < framesAlvo)
                {
                    int n = source.ReadStereo16(buf, hopBytes);
                    if (n < 4)
                        break;

                    int frames = n / 4;
                    double somaSq = 0;
                    for (int f = 0; f < frames; f++)
                    {
                        int off = f * 4;
                        short sl = (short)(buf[off] | (buf[off + 1] << 8));
                        short srS = (short)(buf[off + 2] | (buf[off + 3] << 8));
                        double mono = (sl + srS) * (0.5 / 32768.0);
                        somaSq += mono * mono;
                    }

                    float rms = (float)Math.Sqrt(somaSq / frames);
                    // Compressão logarítmica destaca transientes suaves e evita que um único pico domine
                    float logE = (float)Math.Log(1.0 + rms * 18.0);
                    energies.Add(logE);

                    lidosFrames += frames;
                }

                if (energies.Count < 400) // < 4 segundos úteis
                {
                    return new BpmDetectionResult
                    {
                        Ok = false,
                        Mensagem = "Trecho insuficiente para estimar o BPM."
                    };
                }

                // Onset envelope: diferença positiva entre frames consecutivos
                int len = energies.Count;
                float[] onset = new float[len];
                double somaOnset = 0;
                for (int i = 1; i < len; i++)
                {
                    float diff = energies[i] - energies[i - 1];
                    if (diff > 0)
                    {
                        onset[i] = diff;
                        somaOnset += diff;
                    }
                }

                double mediaOnset = somaOnset / len;
                if (mediaOnset <= 1e-6)
                {
                    return new BpmDetectionResult
                    {
                        Ok = false,
                        Mensagem = "Não foi possível identificar batidas claras."
                    };
                }

                // Remove média móvel curta (~0.4 s) para realçar ataques rítmicos
                int raio = Math.Max(4, (int)(hopRate * 0.2));
                float[] norm = new float[len];
                double[] prefix = new double[len + 1];
                for (int i = 0; i < len; i++)
                    prefix[i + 1] = prefix[i] + onset[i];

                double varSoma = 0;
                for (int i = 0; i < len; i++)
                {
                    int a = Math.Max(0, i - raio);
                    int b = Math.Min(len, i + raio + 1);
                    double localMean = (prefix[b] - prefix[a]) / (b - a);
                    float v = (float)Math.Max(0.0, onset[i] - localMean * 0.85);
                    norm[i] = v;
                    varSoma += v * v;
                }

                double rmsNorm = Math.Sqrt(varSoma / len);
                if (rmsNorm > 1e-6)
                {
                    float inv = (float)(1.0 / rmsNorm);
                    for (int i = 0; i < len; i++)
                        norm[i] *= inv;
                }

                // Avalia BPMs de 60 a 200 (autocorrelação com soma harmônica 1x, 2x e 4x)
                const int minBpm = 60;
                const int maxBpm = 200;
                double[] scores = new double[maxBpm + 1];
                double melhorScore = double.NegativeInfinity;
                double somaScores = 0;
                int contagem = 0;
                int melhorBpm = 120;

                for (int bpm = minBpm; bpm <= maxBpm; bpm++)
                {
                    double lag1 = hopRate * 60.0 / bpm;
                    double ac1 = AutocorrInterp(norm, lag1);
                    double ac2 = AutocorrInterp(norm, lag1 * 2.0);
                    double ac3 = AutocorrInterp(norm, lag1 * 4.0);

                    double combinado = ac1 * 1.0 + ac2 * 0.55 + ac3 * 0.30;

                    // Leve prior gaussiano centrado em 120 BPM para evitar travar em sub-harmônico extremo
                    double logRatio = Math.Log2(bpm / 120.0);
                    double prior = Math.Exp(-0.5 * (logRatio * logRatio) / (0.65 * 0.65));
                    double score = combinado * (0.75 + 0.25 * prior);

                    scores[bpm] = score;
                    if (score > 0)
                        somaScores += score;
                    contagem++;

                    if (score > melhorScore)
                    {
                        melhorScore = score;
                        melhorBpm = bpm;
                    }
                }

                // Refina em passos de 0.25 BPM perto do melhor candidato
                double bpmRefinado = melhorBpm;
                double melhorRef = double.NegativeInfinity;
                for (double cand = Math.Max(minBpm, melhorBpm - 2.0); cand <= Math.Min(maxBpm, melhorBpm + 2.0); cand += 0.25)
                {
                    double lag1 = hopRate * 60.0 / cand;
                    double sc = AutocorrInterp(norm, lag1)
                                + 0.55 * AutocorrInterp(norm, lag1 * 2.0)
                                + 0.30 * AutocorrInterp(norm, lag1 * 4.0);
                    if (sc > melhorRef)
                    {
                        melhorRef = sc;
                        bpmRefinado = cand;
                    }
                }

                int bpmFinal = Math.Clamp((int)Math.Round(bpmRefinado), 40, 240);

                // Estima alinhamento (fase da primeira batida no trecho analisado)
                double periodHops = hopRate * 60.0 / bpmFinal;
                int passosFase = Math.Max(1, (int)Math.Round(periodHops));
                double melhorEnergiaFase = double.NegativeInfinity;
                int melhorFaseHop = 0;

                for (int p = 0; p < passosFase; p++)
                {
                    double acc = 0;
                    int hits = 0;
                    for (double pos = p; pos < len - 1; pos += periodHops)
                    {
                        int idx = (int)pos;
                        float val = norm[idx];
                        if (idx + 1 < len) val = Math.Max(val, norm[idx + 1] * 0.7f);
                        if (idx > 0) val = Math.Max(val, norm[idx - 1] * 0.7f);
                        acc += val;
                        hits++;
                    }
                    double media = hits > 0 ? acc / hits : 0;
                    if (media > melhorEnergiaFase)
                    {
                        melhorEnergiaFase = media;
                        melhorFaseHop = p;
                    }
                }

                // Projeta a fase para o início absoluto da música (t = 0)
                double beatPeriodSeg = 60.0 / bpmFinal;
                double tBeatNoTrecho = (startFrame / (double)sr) + (melhorFaseHop / hopRate);
                double offsetSeg = tBeatNoTrecho % beatPeriodSeg;
                if (offsetSeg < 0) offsetSeg += beatPeriodSeg;
                int offsetMs = (int)Math.Round(offsetSeg * 1000.0);

                double mediaScore = contagem > 0 ? somaScores / contagem : 0.01;
                double confianca = Math.Clamp((melhorScore / Math.Max(0.01, mediaScore * 2.5)), 0.0, 1.0);

                string nivel = confianca >= 0.72 ? "alta"
                    : confianca >= 0.45 ? "média"
                    : "baixa";

                return new BpmDetectionResult
                {
                    Ok = true,
                    Bpm = bpmFinal,
                    OffsetMs = offsetMs,
                    Confianca = confianca,
                    Mensagem = $"Detectado: {bpmFinal} BPM (confiança {nivel})"
                };
            }
            catch (Exception ex)
            {
                return new BpmDetectionResult
                {
                    Ok = false,
                    Mensagem = $"Erro ao detectar BPM: {ex.Message}"
                };
            }
        }

        private static double AutocorrInterp(float[] data, double lag)
        {
            int i0 = (int)lag;
            if (i0 <= 0 || i0 + 1 >= data.Length - 10)
                return 0.0;

            float frac = (float)(lag - i0);
            int limite = data.Length - i0 - 1;
            double soma = 0;

            for (int i = 0; i < limite; i++)
            {
                float b = data[i + i0] + (data[i + i0 + 1] - data[i + i0]) * frac;
                soma += data[i] * b;
            }

            return limite > 0 ? soma / limite : 0.0;
        }
    }
}
