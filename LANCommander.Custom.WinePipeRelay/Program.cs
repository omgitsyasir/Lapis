using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace LANCommander.Custom.WinePipeRelay
{
    /// <summary>
    /// Runs inside a game's Wine prefix: listens on <c>\\.\pipe\{name}</c> (any number of clients) and frames each
    /// connection over stdio, one frame per line: <c>O {id}</c> connected, <c>D {id} {line}</c> a line of NDJSON,
    /// <c>C {id}</c> closed. Takes <c>D</c> and <c>C</c> frames on stdin for the game. Exits when stdin ends (the
    /// launcher stopped it). Mirrors <c>RelayFrames</c> in the launcher's <c>Custom/Compatibility/WinePipeRelay.cs</c>.
    /// </summary>
    internal static class Program
    {
        private const string ReadySignal = "lapis-relay: listening";
        private const int BufferSize = 64 * 1024;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static readonly object OutputLock = new object();
        private static readonly ConcurrentDictionary<int, Connection> Connections = new ConcurrentDictionary<int, Connection>();

        private static Stream _output;
        private static int _nextId;

        private static int Main(string[] args)
        {
            if (args.Length < 1 || string.IsNullOrWhiteSpace(args[0]))
            {
                Console.Error.WriteLine("usage: lapis-pipe-relay <pipe name>");
                return 2;
            }

            var name = NormalizeName(args[0].Trim());

            _output = Console.OpenStandardOutput();

            new Thread(() => AcceptLoop(name)) { IsBackground = true, Name = "accept" }.Start();

            using (var input = new StreamReader(Console.OpenStandardInput(), Utf8, false))
            {
                string line;

                while ((line = input.ReadLine()) != null)
                    Dispatch(line);
            }

            foreach (var connection in Connections.Values)
                connection.Close();

            return 0;
        }

        private static string NormalizeName(string endpoint)
        {
            const string prefix = @"\\.\pipe\";

            return endpoint.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? endpoint.Substring(prefix.Length) : endpoint;
        }

        private static void AcceptLoop(string name)
        {
            var announced = false;

            while (true)
            {
                NamedPipeServerStream server;

                try
                {
                    // Overlapped, so a pending read doesn't block writes to the same client
                    server = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, BufferSize, BufferSize);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("lapis-relay: can't listen on \\\\.\\pipe\\" + name + ": " + ex.Message);
                    Environment.Exit(3);
                    return;
                }

                if (!announced)
                {
                    Console.Error.WriteLine(ReadySignal + " on \\\\.\\pipe\\" + name);
                    announced = true;
                }

                try
                {
                    server.WaitForConnection();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("lapis-relay: accept failed: " + ex.Message);
                    server.Dispose();
                    Thread.Sleep(200);
                    continue;
                }

                var id = Interlocked.Increment(ref _nextId);
                var connection = new Connection(id, server);

                Connections[id] = connection;
                Send("O " + id);

                new Thread(connection.ReadLoop) { IsBackground = true, Name = "client " + id }.Start();
            }
        }

        private static void Dispatch(string line)
        {
            if (line.Length < 3 || line[1] != ' ')
                return;

            var rest = line.Substring(2);
            var space = rest.IndexOf(' ');
            int id;

            if (!int.TryParse(space < 0 ? rest : rest.Substring(0, space), out id))
                return;

            Connection connection;

            if (!Connections.TryGetValue(id, out connection))
                return;

            if (line[0] == 'D' && space >= 0)
                connection.Write(rest.Substring(space + 1).TrimEnd('\r'));
            else if (line[0] == 'C' && Connections.TryRemove(id, out connection))
                connection.Close();
        }

        private static void Send(string frame)
        {
            var bytes = Utf8.GetBytes(frame + "\n");

            lock (OutputLock)
            {
                try
                {
                    _output.Write(bytes, 0, bytes.Length);
                    _output.Flush();
                }
                catch (IOException)
                {
                    // The launcher is gone
                    Environment.Exit(0);
                }
            }
        }

        private sealed class Connection
        {
            private readonly int _id;
            private readonly NamedPipeServerStream _pipe;
            private readonly object _writeLock = new object();

            public Connection(int id, NamedPipeServerStream pipe)
            {
                _id = id;
                _pipe = pipe;
            }

            public void ReadLoop()
            {
                try
                {
                    using (var reader = new StreamReader(_pipe, Utf8, false, BufferSize, leaveOpen: true))
                    {
                        string line;

                        while ((line = reader.ReadLine()) != null)
                            Send("D " + _id + " " + line);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
                {
                }

                Connection removed;

                if (Connections.TryRemove(_id, out removed))
                {
                    Close();
                    Send("C " + _id);
                }
            }

            public void Write(string line)
            {
                var bytes = Utf8.GetBytes(line + "\n");

                lock (_writeLock)
                {
                    try
                    {
                        _pipe.Write(bytes, 0, bytes.Length);
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
                    {
                    }
                }
            }

            public void Close()
            {
                try
                {
                    if (_pipe.IsConnected)
                        _pipe.Disconnect();
                }
                catch (Exception)
                {
                }

                _pipe.Dispose();
            }
        }
    }
}
