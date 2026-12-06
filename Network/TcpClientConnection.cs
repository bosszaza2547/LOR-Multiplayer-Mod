using System;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading;

namespace RuinaSimpleCoop.Network
{
    public enum ClientEventType
    {
        Connected,
        ConnectFailed,
        PacketReceived,
        Disconnected
    }

    public class ClientEvent
    {
        public ClientEventType Type;
        public NetPacket Packet;
        public string Message;
    }

    public class TcpClientConnection : ICoopClientTransport
    {
        private TcpClient _client;
        private NetworkStream _stream;
        private Thread _workerThread;
        private readonly object _sendLock = new object();
        private readonly ConcurrentQueue<ClientEvent> _events = new ConcurrentQueue<ClientEvent>();

        private volatile bool _running;
        private volatile bool _connected;

        public CoopTransportMode Mode => CoopTransportMode.Tcp;
        public bool IsConnected => _connected;
        public bool IsConnecting => _running && !_connected;
        public string TargetHost { get; private set; }
        public int TargetPort { get; private set; }
        public string TransportSummary => $"TCP {TargetHost}:{TargetPort}";

        public void Tick()
        {
            // TCP uses a background worker thread; events are dequeued directly.
        }

        public void Connect(string host, int port, int timeoutMs = 5000)
        {
            Disconnect();

            TargetHost = host;
            TargetPort = port;
            _running = true;
            _connected = false;

            _workerThread = new Thread(() => ConnectAndReceiveLoop(host, port, timeoutMs))
            {
                IsBackground = true,
                Name = $"RuinaCoop_Client_{host}:{port}"
            };
            _workerThread.Start();
        }

        public void Disconnect()
        {
            bool wasActive = _running || _connected;
            _running = false;
            _connected = false;

            try { _stream?.Close(); } catch { }
            try { _client?.Close(); } catch { }
            _stream = null;
            _client = null;

            if (!wasActive)
            {
                while (_events.TryDequeue(out _)) { }
            }
        }

        public bool TryDequeueEvent(out ClientEvent evt)
        {
            return _events.TryDequeue(out evt);
        }

        public bool Send(PacketType type, string jsonPayload)
        {
            if (!_connected || _stream == null) return false;

            try
            {
                byte[] frame = PacketCodec.Encode(type, jsonPayload);
                lock (_sendLock)
                {
                    if (!_connected || _stream == null) return false;
                    _stream.Write(frame, 0, frame.Length);
                    _stream.Flush();
                }
                return true;
            }
            catch (Exception ex)
            {
                HandleDisconnect($"Send failed: {ex.Message}");
                return false;
            }
        }

        private void ConnectAndReceiveLoop(string host, int port, int timeoutMs)
        {
            try
            {
                var client = new TcpClient();
                client.NoDelay = true;

                IAsyncResult ar = client.BeginConnect(host, port, null, null);
                bool success = ar.AsyncWaitHandle.WaitOne(timeoutMs);
                if (!success || !_running)
                {
                    try { client.Close(); } catch { }
                    if (_running)
                    {
                        _running = false;
                        _events.Enqueue(new ClientEvent
                        {
                            Type = ClientEventType.ConnectFailed,
                            Message = $"Connection timed out ({host}:{port})."
                        });
                    }
                    return;
                }

                client.EndConnect(ar);
                _client = client;
                _stream = client.GetStream();
                _connected = true;

                _events.Enqueue(new ClientEvent
                {
                    Type = ClientEventType.Connected,
                    Message = $"Connected to {host}:{port}"
                });

                while (_running && _connected)
                {
                    NetPacket packet = PacketCodec.ReadFrameBlocking(_stream, "host");
                    if (packet == null)
                    {
                        HandleDisconnect("Host closed the connection.");
                        break;
                    }

                    _events.Enqueue(new ClientEvent
                    {
                        Type = ClientEventType.PacketReceived,
                        Packet = packet
                    });
                }
            }
            catch (Exception ex)
            {
                if (_connected)
                {
                    HandleDisconnect(ex.Message);
                }
                else if (_running)
                {
                    _running = false;
                    _events.Enqueue(new ClientEvent
                    {
                        Type = ClientEventType.ConnectFailed,
                        Message = ex.Message
                    });
                }
            }
        }

        private void HandleDisconnect(string reason)
        {
            bool shouldNotify = _running || _connected;
            _running = false;
            _connected = false;

            try { _stream?.Close(); } catch { }
            try { _client?.Close(); } catch { }
            _stream = null;
            _client = null;

            if (shouldNotify)
            {
                _events.Enqueue(new ClientEvent
                {
                    Type = ClientEventType.Disconnected,
                    Message = reason
                });
            }
        }
    }
}
