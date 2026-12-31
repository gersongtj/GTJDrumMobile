using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Android.Content;
using Android.Hardware.Usb;
using Android.Media.Midi;
using Android.OS;
using GTJDrumMobile.Services;

namespace GTJDrumMobile.Platforms.Android.Services
{
    public class MidiService : Java.Lang.Object, IMidiService
    {
        private const int TimeoutAberturaMs = 5000;

        private readonly MidiManager? midiManager;
        private readonly UsbManager? usbManager;
        private readonly DrumDeviceCallback? deviceCallback;

        private MidiDevice? midiDevice;
        private MidiDeviceInfo? midiDeviceInfo;
        private MidiOutputPort? outputPort;
        private MidiReceiver? receiver;
        private int ultimoStatusMidi;

        public bool EstaConectado { get; private set; }

        public string NomeDispositivo { get; private set; } = string.Empty;

        public string UltimoDiagnostico { get; private set; } = string.Empty;

        public event Action<int, int, int>? NotaRecebida;

        public event Action<bool, string>? ConexaoAlterada;

        public MidiService()
        {
            var context = global::Android.App.Application.Context;

            midiManager = context.GetSystemService(Context.MidiService) as MidiManager;
            usbManager = context.GetSystemService(Context.UsbService) as UsbManager;

            if (midiManager != null)
            {
                deviceCallback = new DrumDeviceCallback(this);
                var looper = Looper.MainLooper ?? Looper.MyLooper();
                var handler = looper != null ? new Handler(looper) : null;
#pragma warning disable CA1422 // Compatibilidade com Android 6–12 (API 23–32)
                midiManager.RegisterDeviceCallback(deviceCallback, handler);
#pragma warning restore CA1422
            }
        }

        public async Task<bool> ConectarAsync()
        {
            if (EstaConectado)
                return true;

            var log = new StringBuilder();

            if (Build.VERSION.SdkInt < BuildVersionCodes.M)
            {
                UltimoDiagnostico = "Android anterior ao 6.0 (API 23) não suporta Android.Media.Midi.";
                return false;
            }

            if (midiManager == null)
            {
                UltimoDiagnostico = "Serviço MIDI (MidiManager) indisponível neste aparelho.";
                return false;
            }

            try
            {
#pragma warning disable CA1422 // Compatibilidade com Android 6–12 (API 23–32)
                var dispositivos = midiManager.GetDevices();
#pragma warning restore CA1422

                if (dispositivos == null || dispositivos.Length == 0)
                {
                    log.AppendLine("MidiManager: 0 dispositivos MIDI encontrados.");
                    AnexarDiagnosticoUsb(log);
                    UltimoDiagnostico = log.ToString().Trim();
                    return false;
                }

                // Prioriza dispositivos USB; se não houver, tenta Bluetooth/outros com porta de saída.
                var ordenados = dispositivos
                    .OrderBy(d => d.Type == MidiDeviceType.Usb ? 0 : d.Type == MidiDeviceType.Bluetooth ? 1 : 2)
                    .ToList();

                log.AppendLine($"MidiManager: {ordenados.Count} dispositivo(s):");

                foreach (var info in ordenados)
                {
                    string nome = ObterNomeDispositivo(info);
                    var portas = info.GetPorts() ?? Array.Empty<MidiDeviceInfo.PortInfo>();
                    var portasSaida = portas
                        .Where(p => p.Type == MidiPortType.Output)
                        .ToList();

                    log.AppendLine($"• {nome} [Tipo={info.Type}, Saídas={portasSaida.Count}, Entradas={info.InputPortCount}]");

                    if (portasSaida.Count == 0)
                    {
                        log.AppendLine("  (sem porta de saída MIDI — ignorado)");
                        continue;
                    }

                    // Abre o dispositivo uma vez e tenta cada porta de saída pelo PortNumber real.
                    var device = await AbrirDispositivoAsync(info);
                    if (device == null)
                    {
                        log.AppendLine("  Falha ao abrir dispositivo (OpenDevice retornou null).");
                        continue;
                    }

                    foreach (var porta in portasSaida)
                    {
                        // IMPORTANTE: OpenOutputPort exige PortNumber (índice entre portas de saída),
                        // e NÃO o índice do array GetPorts() que mistura Input e Output.
                        int numeroPorta = porta.PortNumber;
                        string nomePorta = string.IsNullOrWhiteSpace(porta.Name)
                            ? $"Porta {numeroPorta}"
                            : porta.Name;

                        try
                        {
                            var portaAberta = device.OpenOutputPort(numeroPorta);
                            if (portaAberta == null)
                            {
                                log.AppendLine($"  Porta de saída #{numeroPorta} ({nomePorta}): retornou null (pode estar em uso por outro app).");
                                continue;
                            }

                            midiDevice = device;
                            midiDeviceInfo = info;
                            outputPort = portaAberta;
                            receiver = new DrumMidiReceiver(this);
                            ultimoStatusMidi = 0;

                            outputPort.Connect(receiver);

                            EstaConectado = true;
                            NomeDispositivo = nome;

                            log.AppendLine($"  Conectado em #{numeroPorta} ({nomePorta})!");
                            UltimoDiagnostico = log.ToString().Trim();
                            ConexaoAlterada?.Invoke(true, nome);
                            return true;
                        }
                        catch (Exception exPorta)
                        {
                            log.AppendLine($"  Erro na porta #{numeroPorta} ({nomePorta}): {exPorta.Message}");
                        }
                    }

                    // Nenhuma porta de saída abriu neste dispositivo — libera o handle.
                    try { device.Close(); } catch { }
                }

                AnexarDiagnosticoUsb(log);
            }
            catch (Exception ex)
            {
                log.AppendLine($"Erro MIDI: {ex.Message}");
                System.Diagnostics.Debug.WriteLine("Erro MIDI: " + ex);
            }

            UltimoDiagnostico = log.ToString().Trim();
            return false;
        }

        private async Task<MidiDevice?> AbrirDispositivoAsync(MidiDeviceInfo info)
        {
            if (midiManager == null)
                return null;

            var tcs = new TaskCompletionSource<MidiDevice?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            var looper = Looper.MainLooper ?? Looper.MyLooper();
            midiManager.OpenDevice(
                info,
                new DeviceOpenedListener(tcs),
                looper != null ? new Handler(looper) : null);

            var concluida = await Task.WhenAny(tcs.Task, Task.Delay(TimeoutAberturaMs));
            if (concluida != tcs.Task)
                return null;

            return await tcs.Task;
        }

        private static string ObterNomeDispositivo(MidiDeviceInfo info)
        {
            var props = info.Properties;
            if (props != null)
            {
                string? nome = props.GetString(MidiDeviceInfo.PropertyName);
                if (!string.IsNullOrWhiteSpace(nome))
                    return nome;

                string? fabricante = props.GetString(MidiDeviceInfo.PropertyManufacturer);
                string? produto = props.GetString(MidiDeviceInfo.PropertyProduct);
                string combinado = $"{fabricante} {produto}".Trim();
                if (!string.IsNullOrWhiteSpace(combinado))
                    return combinado;
            }

            return $"MIDI #{info.Id}";
        }

        private void AnexarDiagnosticoUsb(StringBuilder log)
        {
            try
            {
                var listaUsb = usbManager?.DeviceList;
                if (listaUsb == null || listaUsb.Count == 0)
                {
                    log.AppendLine("UsbManager: nenhum dispositivo USB detectado (verifique cabo OTG/modo USB).");
                    return;
                }

                log.AppendLine($"UsbManager: {listaUsb.Count} dispositivo(s) USB:");
                foreach (var usb in listaUsb.Values)
                {
                    bool temMidi = false;
                    for (int i = 0; i < usb.InterfaceCount; i++)
                    {
                        var iface = usb.GetInterface(i);
                        if (iface.InterfaceClass == UsbClass.Audio &&
                            (int)iface.InterfaceSubclass == 3)
                        {
                            temMidi = true;
                            break;
                        }
                    }

                    bool temPermissao = usbManager!.HasPermission(usb);
                    string nomeUsb = !string.IsNullOrWhiteSpace(usb.ProductName)
                        ? usb.ProductName
                        : usb.DeviceName;

                    log.AppendLine(
                        $"• USB: {nomeUsb} (VID:{usb.VendorId:X4} PID:{usb.ProductId:X4}, MIDI={temMidi}, Perm={temPermissao})");
                }
            }
            catch (Exception ex)
            {
                log.AppendLine($"UsbManager erro: {ex.Message}");
            }
        }

        private void ProcessarMensagem(byte[] dados, int offset, int count)
        {
            int fim = offset + count;
            int i = offset;

            while (i < fim)
            {
                int b = dados[i] & 0xFF;

                // Mensagens de tempo real (Clock 0xF8, Active Sensing 0xFE, etc.) podem vir em qualquer lugar.
                if (b >= 0xF8)
                {
                    i++;
                    continue;
                }

                // SysEx / System Common cancelam o running status.
                if (b >= 0xF0)
                {
                    ultimoStatusMidi = 0;
                    i++;
                    continue;
                }

                int status;
                if ((b & 0x80) != 0)
                {
                    status = b;
                    ultimoStatusMidi = status;
                    i++;
                }
                else
                {
                    // Running status: reutiliza o último byte de status recebido.
                    status = ultimoStatusMidi;
                    if (status == 0)
                    {
                        i++;
                        continue;
                    }
                }

                int tipo = status & 0xF0;

                // Mensagens com 2 bytes de dados: Note Off, Note On, Poly Aftertouch, CC, Pitch Bend.
                if (tipo == 0x80 || tipo == 0x90 || tipo == 0xA0 || tipo == 0xB0 || tipo == 0xE0)
                {
                    if (i + 1 >= fim)
                        break;

                    int d1 = dados[i] & 0x7F;
                    int d2 = dados[i + 1] & 0x7F;
                    i += 2;

                    if (tipo == 0x90 && d2 > 0)
                    {
                        NotaRecebida?.Invoke(status, d1, d2);
                    }
                }
                // Mensagens com 1 byte de dados: Program Change, Channel Aftertouch.
                else if (tipo == 0xC0 || tipo == 0xD0)
                {
                    i += 1;
                }
            }
        }

        private void NotificarDispositivoRemovido(MidiDeviceInfo? info)
        {
            if (!EstaConectado || info == null || midiDeviceInfo == null)
                return;

            if (info.Id == midiDeviceInfo.Id)
            {
                UltimoDiagnostico = $"Dispositivo desconectado: {NomeDispositivo}";
                DesconectarInterno(notificar: true);
            }
        }

        public void Desconectar()
        {
            DesconectarInterno(notificar: true);
        }

        private void DesconectarInterno(bool notificar)
        {
            try
            {
                if (outputPort != null && receiver != null)
                {
                    try { outputPort.Disconnect(receiver); } catch { }
                }

                try { outputPort?.Close(); } catch { }
                try { midiDevice?.Close(); } catch { }
            }
            finally
            {
                bool estavaConectado = EstaConectado;
                EstaConectado = false;
                NomeDispositivo = string.Empty;
                outputPort = null;
                midiDevice = null;
                midiDeviceInfo = null;
                receiver = null;
                ultimoStatusMidi = 0;

                if (notificar && estavaConectado)
                    ConexaoAlterada?.Invoke(false, string.Empty);
            }
        }

        private class DeviceOpenedListener : Java.Lang.Object, MidiManager.IOnDeviceOpenedListener
        {
            private readonly TaskCompletionSource<MidiDevice?> tcs;

            public DeviceOpenedListener(TaskCompletionSource<MidiDevice?> tcs)
            {
                this.tcs = tcs;
            }

            public void OnDeviceOpened(MidiDevice? device)
            {
                tcs.TrySetResult(device);
            }
        }

        private class DrumDeviceCallback : MidiManager.DeviceCallback
        {
            private readonly MidiService servico;

            public DrumDeviceCallback(MidiService servico)
            {
                this.servico = servico;
            }

            public override void OnDeviceRemoved(MidiDeviceInfo? device)
            {
                servico.NotificarDispositivoRemovido(device);
            }
        }

        private class DrumMidiReceiver : MidiReceiver
        {
            private readonly MidiService servico;

            public DrumMidiReceiver(MidiService servico)
            {
                this.servico = servico;
            }

            public override void OnSend(byte[]? data, int offset, int count, long timestamp)
            {
                if (data == null || count <= 0)
                    return;

                servico.ProcessarMensagem(data, offset, count);
            }
        }
    }
}
