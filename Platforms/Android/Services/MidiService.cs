
using System;
using System.Threading.Tasks;
using Android.Content;
using Android.Media.Midi;
using Android.OS;
using GTJDrumMobile.Services;

namespace GTJDrumMobile.Platforms.Android.Services
{
    public class MidiService : Java.Lang.Object, IMidiService
    {
        private MidiManager midiManager;
        private MidiDevice midiDevice;
        private MidiOutputPort outputPort;
        private MidiReceiver receiver;

        private TaskCompletionSource<bool> conexaoTarefa;

        public bool EstaConectado { get; private set; }

        public event Action<int, int, int> NotaRecebida;

        public MidiService()
        {
            var context = global::Android.App.Application.Context;

            midiManager = context.GetSystemService(
                Context.MidiService) as MidiManager;
        }

        public async Task<bool> ConectarAsync()
        {
            if (EstaConectado)
                return true;

            if (midiManager == null)
                return false;

            try
            {
                var dispositivos = midiManager.GetDevices();

                foreach (var info in dispositivos)
                {
                    if ((int)info.Type != 1)
                        continue;

                    var portas = info.GetPorts();

                    for (int i = 0; i < portas.Length; i++)
                    {
                        if (portas[i].Type != MidiPortType.Output)
                            continue;

                        conexaoTarefa =
                            new TaskCompletionSource<bool>();

                        midiManager.OpenDevice(
                            info,
                            new DeviceOpenedListener(this, i),
                            new Handler(Looper.MainLooper));

                        bool conectado = await conexaoTarefa.Task;

                        if (conectado)
                            return true;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "Erro MIDI: " + ex.Message);
            }

            return false;
        }

        private void AbrirPorta(
            MidiDevice device, int numeroPorta)
        {
            try
            {
                if (device == null)
                {
                    conexaoTarefa?.TrySetResult(false);
                    return;
                }

                midiDevice = device;

                outputPort = midiDevice.OpenOutputPort(numeroPorta);

                if (outputPort == null)
                {
                    conexaoTarefa?.TrySetResult(false);
                    return;
                }

                receiver = new DrumMidiReceiver(this);

                outputPort.Connect(receiver);

                EstaConectado = true;

                conexaoTarefa?.TrySetResult(true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "Erro ao abrir porta MIDI: " + ex.Message);

                conexaoTarefa?.TrySetResult(false);
            }
        }

        private void ProcessarMensagem(
            byte[] dados, int offset, int count)
        {
            int fim = offset + count;

            for (int i = offset; i < fim; i++)
            {
                int status = dados[i] & 0xFF;

                if ((status & 0xF0) == 0x90 &&
                    i + 2 < fim)
                {
                    int nota = dados[i + 1] & 0x7F;
                    int velocity = dados[i + 2] & 0x7F;

                    if (velocity > 0)
                    {
                        NotaRecebida?.Invoke(
                            status, nota, velocity);
                    }

                    i += 2;
                }
            }
        }

        public void Desconectar()
        {
            try
            {
                outputPort?.Disconnect(receiver);
                outputPort?.Close();
                midiDevice?.Close();

                EstaConectado = false;

                outputPort = null;
                midiDevice = null;
                receiver = null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "Erro ao desconectar MIDI: " + ex.Message);
            }
        }

        private class DeviceOpenedListener :
            Java.Lang.Object, MidiManager.IOnDeviceOpenedListener
        {
            private readonly MidiService servico;
            private readonly int numeroPorta;

            public DeviceOpenedListener(
                MidiService servico, int numeroPorta)
            {
                this.servico = servico;
                this.numeroPorta = numeroPorta;
            }

            public void OnDeviceOpened(MidiDevice device)
            {
                servico.AbrirPorta(device, numeroPorta);
            }
        }

        private class DrumMidiReceiver : MidiReceiver
        {
            private readonly MidiService servico;

            public DrumMidiReceiver(MidiService servico)
            {
                this.servico = servico;
            }

            public override void OnSend(
                byte[] data,
                int offset,
                int count,
                long timestamp)
            {
                servico.ProcessarMensagem(
                    data, offset, count);
            }
        }
    }
}
