using System;
using System.Threading;

namespace MscMp.Server
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            var options = ServerOptions.FromArgs(args);

            var server = new GameServer(options);
            try
            {
                server.Start();
            }
            catch (Exception e)
            {
                Log.Error("Не удалось запустить сервер: " + e.Message);
                return 1;
            }

            Log.Info("Нажмите Ctrl+C для остановки.");
            var reset = new ManualResetEventSlim(false);
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; reset.Set(); };
            reset.Wait();

            server.Stop();
            Log.Info("Сервер остановлен.");
            return 0;
        }
    }
}
