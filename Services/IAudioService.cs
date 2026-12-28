
using System.Threading.Tasks;

namespace GTJDrumMobile.Services
{
    public interface IAudioService
    {
        Task CarregarSomAsync(
            int notaMidi,
            string caminhoWav);

        void Reproduzir(
            int notaMidi,
            int velocity);

        void PararTodos();
    }
}
