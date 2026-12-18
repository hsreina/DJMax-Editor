using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace DJMaxEditor
{
    // Single-instance coordination: the first process owns a named mutex and hosts a named-pipe
    // server; later processes forward their file arguments to it and exit, so every chart opens
    // as a tab in the already-running editor.
    static class SingleInstance
    {
        private const string MutexName = @"Local\DJMaxEditor.SingleInstance";
        private static readonly string PipeName = BuildPerUserSessionPipeName();
        private const int MaxPayloadBytes = 64 * 1024;
        private const int PollIntervalMs = 200;
        private const int ReadTimeoutMs = 5000;

        private static string BuildPerUserSessionPipeName()
        {
            string sid;
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    sid = identity?.User?.Value ?? Environment.UserName ?? "user";
                }
            }
            catch
            {
                sid = Environment.UserName ?? "user";
            }

            int sessionId = 0;
            try
            {
                sessionId = Process.GetCurrentProcess().SessionId;
            }
            catch
            {
            }

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sid + "|" + sessionId));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return "DJMaxEditor.SingleInstance." + sb;
            }
        }

        private static PipeSecurity CreateCurrentUserPipeSecurity()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    SecurityIdentifier userSid = identity?.User;
                    if (userSid == null)
                    {
                        return null;
                    }

                    var security = new PipeSecurity();
                    security.AddAccessRule(new PipeAccessRule(
                        userSid,
                        PipeAccessRights.FullControl,
                        AccessControlType.Allow));
                    return security;
                }
            }
            catch
            {
                return null;
            }
        }

        // The returned mutex must stay referenced (or undisposed) for the whole process lifetime:
        // the named mutex only exists while at least one handle to it is open.
        public static Mutex TryAcquireFirst(out bool isFirstInstance)
        {
            bool createdNew;
            var mutex = new Mutex(false, MutexName, out createdNew);
            isFirstInstance = createdNew;
            return mutex;
        }

        private static SecurityIdentifier GetCurrentUserSid()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    return identity?.User;
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool IsPipeOwnedByCurrentUser(NamedPipeClientStream client, SecurityIdentifier currentUserSid)
        {
            if (currentUserSid == null)
            {
                return false;
            }
            try
            {
                IdentityReference owner = client.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
                return owner != null && owner.Equals(currentUserSid);
            }
            catch
            {
                return false;
            }
        }

        // Payload is newline-separated absolute paths (Windows paths cannot contain newlines);
        // an empty payload means "just bring the running window to the front".
        public static bool TrySendToFirstInstance(string[] paths, int timeoutMs)
        {
            string payload = paths == null || paths.Length == 0
                ? string.Empty
                : string.Join("\n", paths);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            if (bytes.Length > MaxPayloadBytes)
            {
                return false;
            }

            SecurityIdentifier currentUserSid = GetCurrentUserSid();
            if (currentUserSid == null)
            {
                return false;
            }

            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            for (;;)
            {
                try
                {
                    using (var client = new NamedPipeClientStream(
                        ".",
                        PipeName,
                        PipeAccessRights.Write | PipeAccessRights.ReadPermissions,
                        PipeOptions.None,
                        TokenImpersonationLevel.None,
                        HandleInheritability.None))
                    {
                        int remaining = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
                        client.Connect(remaining);
                        if (!IsPipeOwnedByCurrentUser(client, currentUserSid))
                        {
                            Diagnostics.DiagnosticLog.Write("singleinstance.security",
                                "Refused to send file arguments to a named pipe not owned by the current user.");
                            return false;
                        }
                        client.Write(bytes, 0, bytes.Length);
                        client.Flush();
                        try
                        {
                            client.WaitForPipeDrain();
                        }
                        catch (IOException)
                        {
                            // The server may close its end right after reading; the payload
                            // was already delivered, so this is still a success.
                        }
                        return true;
                    }
                }
                catch (TimeoutException)
                {
                    // First instance is still starting up; retry until the deadline.
                }
                catch (IOException)
                {
                    // Server is between listeners; retry until the deadline.
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    return false;
                }
                Thread.Sleep(PollIntervalMs);
            }
        }

        public static IDisposable StartServer(Action<string[]> onFiles)
        {
            var server = new PipeServer(onFiles);
            server.Start();
            return server;
        }

        private sealed class PipeServer : IDisposable
        {
            private readonly Action<string[]> _onFiles;
            private readonly CancellationTokenSource _stopCts = new CancellationTokenSource();
            private volatile bool _stop;
            private Thread _thread;

            public PipeServer(Action<string[]> onFiles)
            {
                _onFiles = onFiles;
            }

            public void Start()
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "SingleInstancePipeServer" };
                _thread.Start();
            }

            public void Dispose()
            {
                if (_stop)
                {
                    return;
                }
                _stop = true;
                try { _stopCts.Cancel(); } catch { }
                Thread t = _thread;
                bool joined = t == null || ReferenceEquals(t, Thread.CurrentThread) || t.Join(500);
                if (joined)
                {
                    try { _stopCts.Dispose(); } catch { }
                }
            }

            private void Run()
            {
                PipeSecurity security = CreateCurrentUserPipeSecurity();
                if (security == null)
                {
                    // Fail closed: never create a named pipe with a default permissive DACL.
                    Diagnostics.DiagnosticLog.Write("singleinstance.security",
                        "Skipped starting IPC pipe server because user-scoped PipeSecurity could not be created.");
                    return;
                }

                CancellationToken stopToken;
                try
                {
                    stopToken = _stopCts.Token;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                try
                {
                    while (!_stop && !stopToken.IsCancellationRequested)
                    {
                        try
                        {
                            using (var pipe = new NamedPipeServerStream(
                                PipeName,
                                PipeDirection.In,
                                1,
                                PipeTransmissionMode.Byte,
                                PipeOptions.Asynchronous,
                                4096,
                                4096,
                                security))
                            {
                                try
                                {
                                    pipe.WaitForConnectionAsync(stopToken).GetAwaiter().GetResult();
                                }
                                catch (OperationCanceledException)
                                {
                                    return;
                                }

                                if (!TryReadPayload(pipe, stopToken, out string[] paths))
                                {
                                    continue;
                                }

                                try
                                {
                                    _onFiles?.Invoke(paths);
                                }
                                catch (Exception ex)
                                {
                                    Diagnostics.DiagnosticLog.Exception("singleinstance.callback", ex);
                                }
                            }
                        }
                        catch (ObjectDisposedException)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            if (_stop || stopToken.IsCancellationRequested)
                            {
                                return;
                            }
                            Diagnostics.DiagnosticLog.Exception("singleinstance.server", ex);
                            Thread.Sleep(PollIntervalMs);
                        }
                    }
                }
                finally
                {
                    if (_stop)
                    {
                        try { _stopCts.Dispose(); } catch { }
                    }
                }
            }

            private static bool TryReadPayload(
                NamedPipeServerStream pipe,
                CancellationToken stopToken,
                out string[] paths)
            {
                paths = null;
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken))
                using (var ms = new MemoryStream())
                {
                    readCts.CancelAfter(ReadTimeoutMs);
                    // On .NET Framework 4.8, NamedPipeServerStream.ReadAsync inherits Stream.ReadAsync
                    // and ignores CancellationToken once an async read is pending. Closing the pipe on
                    // cancellation reliably aborts a stalled client and prevents permanent IPC deadlock.
                    using (readCts.Token.Register(() => { try { pipe.Close(); } catch { } }))
                    {
                        var buffer = new byte[4096];
                        try
                        {
                            int read;
                            while ((read = pipe.ReadAsync(buffer, 0, buffer.Length, readCts.Token)
                                .GetAwaiter().GetResult()) > 0)
                            {
                                if (ms.Length + read > MaxPayloadBytes)
                                {
                                    Diagnostics.DiagnosticLog.Write("singleinstance.drop",
                                        "Dropped oversized IPC payload.");
                                    return false;
                                }
                                ms.Write(buffer, 0, read);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            return false;
                        }
                        catch (ObjectDisposedException)
                        {
                            return false;
                        }
                        catch (IOException)
                        {
                            return false;
                        }
                    }

                    if (readCts.IsCancellationRequested)
                    {
                        return false;
                    }

                    string payload = Encoding.UTF8.GetString(ms.ToArray());
                    paths = payload.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    return true;
                }
            }
        }
    }
}
