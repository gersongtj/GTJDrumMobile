
using System;
using System.Threading.Tasks;

namespace GTJDrumMobile.Services
{
    public interface IMidiService
    {
        bool EstaConectado { get; }

        event Action<int, int, int> NotaRecebida;

        Task<bool> ConectarAsync();

        void Desconectar();
    }
}
