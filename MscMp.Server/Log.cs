using System;

namespace MscMp.Server
{
    public static class Log
    {
        private static readonly object Gate = new object();

        public static void Info(string msg) { Write("INFO ", msg, ConsoleColor.Gray); }
        public static void Warn(string msg) { Write("WARN ", msg, ConsoleColor.Yellow); }
        public static void Error(string msg) { Write("ERROR", msg, ConsoleColor.Red); }

        private static void Write(string level, string msg, ConsoleColor color)
        {
            lock (Gate)
            {
                Console.ForegroundColor = color;
                Console.WriteLine("{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}", DateTime.Now, level, msg);
                Console.ResetColor();
            }
        }
    }
}
