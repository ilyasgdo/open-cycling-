using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Velo.Presentation.Companion
{
    public struct CompanionTelemetryState
    {
        public float PowerWatts;
        public float WattsPerKg;
        public float CadenceRpm;
        public float HeartRateBpm;
        public float SpeedKmh;
        public float DistanceKm;
        public float ElevationGainMeters;
        public float GradePercent;
        public float NormalizedPowerWatts;
        public float Tss;
        public float DraftingWattsSaved;
        public double ElapsedSeconds;
        public bool IsWorkoutActive;
        public float WorkoutTargetWatts;
        public int WorkoutBiasPercent;
    }

    /// <summary>
    /// Sprint E Embedded Wi-Fi Mobile Companion Web Server (port 8080):
    /// Serves a sleek dark touch-friendly handlebar dashboard (`GET /`), live telemetry JSON (`GET /api/state`),
    /// and remote action commands (`POST /api/cmd?action=...`) executed safely on Unity's main thread.
    /// Zero external dependencies, works on macOS without root/URL ACLs, and strictly 0 B GC on main thread!
    /// </summary>
    public sealed class CompanionWebServer : IDisposable
    {
        public const int DefaultPort = 8080;

        private readonly int _port;
        private readonly ConcurrentQueue<string> _pendingCommands = new ConcurrentQueue<string>();
        private readonly object _stateLock = new object();
        private CompanionTelemetryState _latestState;
        private string _routeTitle = "VELO";
        private string _cameraLabel = "CAM 1";
        private string _weatherLabel = "Soleil";

        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private bool _isRunning;

        public bool IsRunning => _isRunning;
        public int Port => _port;
        public string LanUrl { get; private set; }

        public CompanionWebServer(int port = DefaultPort)
        {
            _port = port;
            LanUrl = $"http://{DetectLocalLanIp()}:{_port}";
        }

        public bool Start()
        {
            if (_isRunning) return true;
            try
            {
                _cts = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, _port);
                _listener.Start();
                _isRunning = true;
                LanUrl = $"http://{DetectLocalLanIp()}:{_port}";
                _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
                return true;
            }
            catch (Exception)
            {
                _isRunning = false;
                return false;
            }
        }

        public void UpdateTelemetry(in CompanionTelemetryState state)
        {
            lock (_stateLock)
            {
                _latestState = state;
            }
        }

        public void UpdateLabels(string routeTitle, string cameraLabel, string weatherLabel)
        {
            lock (_stateLock)
            {
                _routeTitle = routeTitle ?? "VELO";
                _cameraLabel = cameraLabel ?? "CAM 1";
                _weatherLabel = weatherLabel ?? "Soleil";
            }
        }

        public bool TryDequeueCommand(out string command)
        {
            return _pendingCommands.TryDequeue(out command);
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _isRunning)
            {
                try
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync();
                    _ = Task.Run(() => HandleClientAsync(client), ct);
                }
                catch (Exception)
                {
                    if (ct.IsCancellationRequested) break;
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 3000;
                    client.SendTimeout = 3000;
                    using (NetworkStream stream = client.GetStream())
                    {
                        byte[] buf = new byte[2048];
                        int read = await stream.ReadAsync(buf, 0, buf.Length);
                        if (read <= 0) return;

                        string req = Encoding.UTF8.GetString(buf, 0, read);
                        string firstLine = req.Split('\n')[0].Trim();
                        string[] parts = firstLine.Split(' ');
                        if (parts.Length < 2) return;
                        string pathAndQuery = parts[1];

                        if (pathAndQuery.StartsWith("/api/state", StringComparison.Ordinal))
                        {
                            string json = BuildStateJson();
                            await WriteHttpResponseAsync(stream, "200 OK", "application/json; charset=utf-8", json);
                        }
                        else if (pathAndQuery.StartsWith("/api/cmd", StringComparison.Ordinal))
                        {
                            string action = ExtractQueryParam(pathAndQuery, "action");
                            if (!string.IsNullOrEmpty(action))
                            {
                                _pendingCommands.Enqueue(action);
                            }
                            await WriteHttpResponseAsync(stream, "200 OK", "application/json; charset=utf-8", "{\"ok\":true}");
                        }
                        else
                        {
                            await WriteHttpResponseAsync(stream, "200 OK", "text/html; charset=utf-8", CompanionHtmlPage);
                        }
                    }
                }
                catch (Exception)
                {
                    // Client disconnected early
                }
            }
        }

        private string BuildStateJson()
        {
            CompanionTelemetryState s;
            string route, cam, weather;
            lock (_stateLock)
            {
                s = _latestState;
                route = _routeTitle;
                cam = _cameraLabel;
                weather = _weatherLabel;
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "{{\"w\":{0:F0},\"wkg\":{1:F2},\"rpm\":{2:F0},\"bpm\":{3:F0},\"kmh\":{4:F1},\"dist\":{5:F2},\"elev\":{6:F0},\"grade\":{7:F1},\"np\":{8:F0},\"tss\":{9:F0},\"draft\":{10:F0},\"sec\":{11:F0},\"wActive\":{12},\"wTarget\":{13:F0},\"wBias\":{14},\"route\":\"{15}\",\"cam\":\"{16}\",\"weather\":\"{17}\"}}",
                s.PowerWatts, s.WattsPerKg, s.CadenceRpm, s.HeartRateBpm, s.SpeedKmh, s.DistanceKm,
                s.ElevationGainMeters, s.GradePercent, s.NormalizedPowerWatts, s.Tss, s.DraftingWattsSaved,
                s.ElapsedSeconds, s.IsWorkoutActive ? "true" : "false", s.WorkoutTargetWatts, s.WorkoutBiasPercent,
                EscapeJson(route), EscapeJson(cam), EscapeJson(weather));
        }

        private static string EscapeJson(string s)
        {
            return (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string ExtractQueryParam(string pathAndQuery, string key)
        {
            int qIdx = pathAndQuery.IndexOf('?');
            if (qIdx < 0) return string.Empty;
            string[] pairs = pathAndQuery.Substring(qIdx + 1).Split('&');
            string prefix = key + "=";
            for (int i = 0; i < pairs.Length; i++)
            {
                if (pairs[i].StartsWith(prefix, StringComparison.Ordinal))
                {
                    return Uri.UnescapeDataString(pairs[i].Substring(prefix.Length));
                }
            }
            return string.Empty;
        }

        private static async Task WriteHttpResponseAsync(NetworkStream stream, string status, string contentType, string body)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string header =
                $"HTTP/1.1 {status}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {bodyBytes.Length}\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.UTF8.GetBytes(header);
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
            await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length);
            await stream.FlushAsync();
        }

        public static string DetectLocalLanIp()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ip.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip.Address))
                        {
                            string s = ip.Address.ToString();
                            if (s.StartsWith("192.168.") || s.StartsWith("10.") || s.StartsWith("172."))
                            {
                                return s;
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Fallback to loopback
            }
            return "127.0.0.1";
        }

        public void Dispose()
        {
            _isRunning = false;
            try { _cts?.Cancel(); } catch (Exception) { }
            try { _listener?.Stop(); } catch (Exception) { }
            _cts?.Dispose();
        }

        private const string CompanionHtmlPage = @"<!DOCTYPE html>
<html lang='fr'>
<head>
<meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no'>
<title>VELO Companion</title>
<style>
  *{box-sizing:border-box;font-family:-apple-system,BlinkMacSystemFont,sans-serif;}
  body{margin:0;background:#0b101b;color:#f4f7fb;padding:14px;}
  .hdr{display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;}
  .logo{background:#fc6619;color:#fff;font-weight:900;padding:6px 14px;border-radius:8px;font-size:18px;letter-spacing:1px;}
  .route{font-size:13px;color:#9eb0c8;text-align:right;}
  .hero{background:#162032;border-radius:14px;padding:16px;text-align:center;margin-bottom:10px;border-left:6px solid #fc6619;}
  .watts{font-size:56px;font-weight:900;line-height:1;}
  .sub{font-size:16px;color:#b2c2d8;margin-top:6px;}
  .grid{display:grid;grid-template-columns:repeat(3,1fr);gap:8px;margin-bottom:12px;}
  .card{background:#162032;border-radius:10px;padding:10px;text-align:center;}
  .val{font-size:21px;font-weight:800;}
  .lbl{font-size:11px;color:#8ea2bc;text-transform:uppercase;margin-top:2px;}
  .draft{background:#143825;color:#3ae37d;border-radius:10px;padding:8px;text-align:center;font-weight:800;margin-bottom:10px;display:none;}
  .btns{display:grid;grid-template-columns:repeat(2,1fr);gap:10px;}
  button{border:none;border-radius:12px;padding:15px 10px;font-size:15px;font-weight:800;color:#fff;background:#24344e;active:scale(0.97);}
  button.orange{background:#fc6619;} button.blue{background:#2294f2;} button.green{background:#22b862;} button.red{background:#cc383c;}
</style>
</head>
<body>
  <div class='hdr'><div class='logo'>VELO</div><div class='route' id='route'>Companion Wi-Fi</div></div>
  <div class='hero'>
    <div class='watts'><span id='w'>0</span> <span style='font-size:24px'>W</span></div>
    <div class='sub'><span id='wkg'>0.00</span> W/kg · <span id='rpm'>0</span> RPM · <span id='bpm'>--</span> BPM</div>
  </div>
  <div class='draft' id='draftBox'>ASPIRATION : -0 W</div>
  <div class='grid'>
    <div class='card'><div class='val' id='kmh'>0.0</div><div class='lbl'>km/h</div></div>
    <div class='card'><div class='val' id='dist'>0.00</div><div class='lbl'>km</div></div>
    <div class='card'><div class='val' id='grade' style='color:#fc6619'>0.0%</div><div class='lbl'>Pente</div></div>
    <div class='card'><div class='val' id='elev'>0m</div><div class='lbl'>D+</div></div>
    <div class='card'><div class='val' id='np'>0 W</div><div class='lbl'>NP</div></div>
    <div class='card'><div class='val' id='tss'>0</div><div class='lbl'>TSS</div></div>
  </div>
  <div class='btns'>
    <button class='orange' onclick='cmd(""rideon"")'>👍 RIDE ON !</button>
    <button class='blue' onclick='cmd(""camera"")' id='camBtn'>📷 CAMÉRA</button>
    <button onclick='cmd(""weather"")' id='wBtn'>🌤 MÉTÉO</button>
    <button onclick='cmd(""uturn"")'>↺ DEMI-TOUR</button>
    <button onclick='cmd(""bias_down"")'>⚡ ERG -1%</button>
    <button onclick='cmd(""bias_up"")'>⚡ ERG +1%</button>
    <button onclick='cmd(""workout_pause"")'>⏸ PAUSE ERG</button>
    <button onclick='cmd(""audio"")'>🔊 SON ON/OFF</button>
    <button class='green' style='grid-column:span 2' onclick='cmd(""finish_fit"")'>🏁 TERMINER & EXPORTER .FIT</button>
  </div>
<script>
function cmd(a){ fetch('/api/cmd?action='+encodeURIComponent(a),{method:'POST'}).catch(()=>{}); }
async function poll(){
  try{
    const r=await fetch('/api/state'); const d=await r.json();
    document.getElementById('w').textContent=d.w;
    document.getElementById('wkg').textContent=d.wkg;
    document.getElementById('rpm').textContent=d.rpm;
    document.getElementById('bpm').textContent=d.bpm>0?d.bpm:'--';
    document.getElementById('kmh').textContent=d.kmh;
    document.getElementById('dist').textContent=d.dist;
    document.getElementById('grade').textContent=(d.grade>=0?'+':'')+d.grade+'%';
    document.getElementById('elev').textContent=d.elev+'m';
    document.getElementById('np').textContent=d.np+' W';
    document.getElementById('tss').textContent=d.tss;
    document.getElementById('route').textContent=d.route;
    document.getElementById('camBtn').textContent='📷 '+d.cam;
    document.getElementById('wBtn').textContent='🌤 '+d.weather;
    const db=document.getElementById('draftBox');
    if(d.draft>=4){ db.style.display='block'; db.textContent='ASPIRATION : -'+d.draft+' W économisés'; } else { db.style.display='none'; }
  }catch(e){}
}
setInterval(poll, 500); poll();
</script>
</body>
</html>";
    }
}
