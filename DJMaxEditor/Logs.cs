using System;

namespace DJMaxEditor
{
    class Logs
    {
        public delegate void AddWriteDelegate(string s);

        public static AddWriteDelegate OnLogWrite { get; set; }

        public static void Write(string content, params object[] args)
        {
            try
            {
                string str = content ?? string.Empty;
                if (args != null && args.Length > 0)
                {
                    str = String.Format(str, args);
                }

                AddWriteDelegate handler = OnLogWrite;
                handler?.Invoke(str);
            }
            catch (Exception e)
            {
                Console.WriteLine("Exception : {0}", e.Message);
            }
        }
    }
}
