using System;
using System.Threading;

namespace DJMaxEditor.libs {

    public class Singleton<T> where T : class, new() {

        public static T GetInstance() {
            return _instance.Value;
        }

        private static readonly Lazy<T> _instance = new Lazy<T>(
            () => (T)Activator.CreateInstance(typeof(T), true),
            LazyThreadSafetyMode.ExecutionAndPublication);

    }
}
