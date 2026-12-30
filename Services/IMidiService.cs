using System;
using System.Threading.Tasks;

namespace GTJDrumMobile.Services
{
    public interface IMidiService
    {
        bool EstaConectado { get; }

        string NomeDispositivo { get; }

        string UltimoDiagnostico { get; }

        event Action<int, int, int>? NotaRecebida;

        event Action<bool, string>? ConexaoAlterada;

        Task<bool> ConectarAsync();

        void Desconectar();
    }
}
