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

            if (options.LocalHost)
            {
                // The mod owns the input pipe. EOF also shuts down the server if the game exits.
                Console.WriteLine("MSCMP_READY");
                System.Diagnostics.Process lobby = null;
                try
                {
                    try { lobby = Porthole.Start(); }
                    catch (Exception) { Console.WriteLine("MSCMP_LOBBY_ERROR"); }
                    Console.ReadLine();
                }
                finally
                {
                    if (lobby != null)
                    {
                        try { if (!lobby.HasExited) lobby.Kill(true); }
                        catch (InvalidOperationException) { }
                        lobby.Dispose();
                    }
                }
            }
            else
            {
                Log.Info("Нажмите Ctrl+C для остановки.");
                var reset = new ManualResetEventSlim(false);
                Console.CancelKeyPress += (s, e) => { e.Cancel = true; reset.Set(); };
                reset.Wait();
            }

            server.Stop();
            Log.Info("Сервер остановлен.");
            return 0;
        }
    }
}
