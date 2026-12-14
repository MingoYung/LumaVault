using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LumaVault.Desktop
{
    internal sealed partial class VaultWindow
    {
        private FileSystemWatcher predictions;
        private string predictionDirectory;
        private IntPtr foregroundHook, focusHook;
        private WinEvent predictionFocusListener;
        private int predictionFocus, rankVersion, nextVersion, rankCapture, nextCapture;
        private readonly Dictionary<string, PredictionRequest> pendingPredictions = new Dictionary<string, PredictionRequest>();
        private readonly Dictionary<string, PredictionRequest> predictionReplies = new Dictionary<string, PredictionRequest>();
        private static readonly Regex PredictionId = new Regex(@"\A[0-9a-f]{16}-[0-9]{1,8}\z", RegexOptions.CultureInvariant);
        private static readonly Regex PredictionWord = new Regex(@"\A(?:[\u3400-\u9fff]{1,10}|[A-Za-z]{2,25}(?:['’-][A-Za-z]{1,9})?)\z", RegexOptions.CultureInvariant);
        private const int PredictionTtl = 7;
        private const int PredictionMaxWait = 3;

        private delegate void WinEvent(IntPtr hook, uint ev, IntPtr hwnd, int objectId, int childId, uint thread, uint milliseconds);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint lo, uint hi, IntPtr module, WinEvent callback, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);

        private sealed class PredictionRequest
        {
            internal string Id, Epoch, Turn, Kind, App, Code;
            internal string SelectionProof, LearnCode;
            internal int SelectionLength;
            internal string[] Options;
            internal int Focus;
            internal bool SeparateEnglishWord;
            internal bool AsciiBoundary;
            internal QuickTarget.PredictionTarget Capture;
            internal DateTime Requested;
        }
        public sealed class PredictionReply
        {
            public string id { get; set; }
            public string status { get; set; }
            public string[] words { get; set; }
            public int workMs { get; set; }
        }

        private void StartPredictionRequests()
        {
            predictionDirectory = Environment.GetEnvironmentVariable("LUMA_INPUT_DIR");
            if (String.IsNullOrEmpty(predictionDirectory)) return;
            try
            {
                Directory.CreateDirectory(predictionDirectory);
                predictionFocusListener = InvalidatePredictions;
                foregroundHook = SetWinEventHook(3, 3, IntPtr.Zero, predictionFocusListener, 0, 0, 2);
                focusHook = SetWinEventHook(0x8005, 0x8005, IntPtr.Zero, predictionFocusListener, 0, 0, 2);
                if (foregroundHook == IntPtr.Zero || focusHook == IntPtr.Zero) { StopPredictionRequests(); return; }
                foreach (var path in Directory.EnumerateFiles(predictionDirectory, "prediction-*.reply")) DeletePrediction(path);
                DeletePrediction(Path.Combine(predictionDirectory, "rank.request"));
                DeletePrediction(Path.Combine(predictionDirectory, "next.request"));
                predictions = new FileSystemWatcher(predictionDirectory, "*.request") { NotifyFilter = NotifyFilters.FileName };
                predictions.Created += QueuePrediction;
                predictions.Renamed += QueuePrediction;
                predictions.EnableRaisingEvents = true;
            }
            catch (IOException) { StopPredictionRequests(); }
            catch (UnauthorizedAccessException) { StopPredictionRequests(); }
        }

        private void StopPredictionRequests()
        {
            if (predictions != null) predictions.Dispose();
            predictions = null;
            if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook);
            if (focusHook != IntPtr.Zero) UnhookWinEvent(focusHook);
            foregroundHook = focusHook = IntPtr.Zero;
            InvalidatePredictions(IntPtr.Zero, 0, IntPtr.Zero, 0, 0, 0, 0);
        }

        private void InvalidatePredictions(IntPtr hook, uint ev, IntPtr hwnd, int objectId, int childId, uint thread, uint milliseconds)
        {
            if (ev == 0x8005 && hwnd != IntPtr.Zero && QuickTarget.GetAncestor(hwnd, 2) != QuickTarget.GetForegroundWindow()) return;
            Interlocked.Increment(ref predictionFocus);
            pendingPredictions.Clear();
            foreach (var request in predictionReplies.Values) DeletePrediction(ReplyPath(request));
            predictionReplies.Clear();
        }

        private static void DeletePrediction(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static PredictionRequest ReadPrediction(string path, string kind)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
            {
                double age = (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds;
                if (file.Length == 0 || file.Length > 850 || age < -1 || age > 2) { File.Delete(path); return null; }
                File.Delete(path);
                using (var reader = new StreamReader(file, new UTF8Encoding(false, true)))
                {
                    var fields = reader.ReadToEnd().TrimEnd('\r', '\n').Split('\t');
                    if (fields.Length < 5 || fields.Length > 13 || !PredictionId.IsMatch(fields[1]) ||
                        !Regex.IsMatch(fields[0], @"\A[0-9a-f]{16}\z") || !Regex.IsMatch(fields[2], @"\A[0-9]{1,8}\z") ||
                        !Regex.IsMatch(fields[3], @"\A[a-z0-9][a-z0-9_.-]{0,55}\z")) return null;
                    var options = fields.Skip(5).ToArray();
                    if (kind == "rank" && (!Regex.IsMatch(fields[4], @"\A[a-z][a-z']{2,31}\z") ||
                        options.Length < 2 || !options.All(PredictionWord.IsMatch))) return null;
                    var request = new PredictionRequest { Id=fields[1], Epoch=fields[0], Turn=fields[2], Kind=kind,
                        App=fields[3], Code=kind=="rank"?fields[4]:"", Options=options, Requested=DateTime.UtcNow };
                    if (kind == "rank") return request;
                    if (fields[4] != "-") return null;
                    request.Options = new string[0];
                    if (options.Length == 0) return request;
                    if (options.Length == 1 && options[0] == "ascii") { request.AsciiBoundary = true; return request; }
                    int length;
                    if (options.Length != 4 || options[0] != "selected" ||
                        !Int32.TryParse(options[1], out length) || length < 1 || length > 35 ||
                        !Regex.IsMatch(options[2], @"\A[0-9a-f]{8}\z") ||
                        !(options[3] == "-" || Regex.IsMatch(options[3], @"\A[a-z][a-z']{1,31}\z"))) return null;
                    request.SelectionLength = length;
                    request.SelectionProof = options[2];
                    request.LearnCode = options[3] == "-" ? "" : options[3];
                    return request;
                }
            }
        }

        private string[] PredictionPolicy(string epoch)
        {
            try
            {
                var file = new FileInfo(Path.Combine(predictionDirectory, "prediction.tsv"));
                if (!file.Exists || file.Length > 3000 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                using (var source = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete)))
                {
                    var lines = source.ReadToEnd().Split(new[] {'\r','\n'}, StringSplitOptions.RemoveEmptyEntries);
                    return lines.Length > 1 && lines[0] == epoch ? lines.Skip(1).ToArray() : null;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private async void QueuePrediction(object sender, FileSystemEventArgs args)
        {
            var kind = args.Name == "rank.request" ? "rank" : args.Name == "next.request" ? "next" : null;
            if (kind == null) return;
            try
            {
                var destination = QuickTarget.GetForegroundWindow();
                int focus = Volatile.Read(ref predictionFocus);
                var request = ReadPrediction(args.FullPath, kind);
                if (request == null || destination == IntPtr.Zero) return;
                request.Focus = focus;
                bool rank = kind == "rank";
                int version = rank ? Interlocked.Increment(ref rankVersion) : Interlocked.Increment(ref nextVersion);
                await Task.Delay(rank ? 36 : 52);
                if (focus != Volatile.Read(ref predictionFocus) || destination != QuickTarget.GetForegroundWindow() ||
                    version != (rank ? Volatile.Read(ref rankVersion) : Volatile.Read(ref nextVersion))) return;
                if ((rank ? Interlocked.CompareExchange(ref rankCapture, 1, 0) : Interlocked.CompareExchange(ref nextCapture, 1, 0)) != 0) return;
                try
                {
                    var policy = PredictionPolicy(request.Epoch);
                    if (policy != null) request.Capture = QuickTarget.CapturePrediction(destination, request.App, policy, request.Code);
                }
                finally
                {
                    if (rank) Interlocked.Exchange(ref rankCapture, 0); else Interlocked.Exchange(ref nextCapture, 0);
                }
                if (request.Capture != null && focus == Volatile.Read(ref predictionFocus) && destination == QuickTarget.GetForegroundWindow() &&
                    (DateTime.UtcNow - request.Requested).TotalMilliseconds < 900)
                    BeginInvoke(new Action(() => SendPrediction(request)));
            }
            // UI Automation providers can disappear while the request is in flight.
            catch (Exception) { }
        }

        private void SendPrediction(PredictionRequest request)
        {
            if (closing || failed || predictions == null || request.Focus != predictionFocus ||
                request.Capture.Target.Root != QuickTarget.GetForegroundWindow()) return;
            foreach (var entry in pendingPredictions.Where(item => (DateTime.UtcNow - item.Value.Requested).TotalSeconds > PredictionMaxWait).ToArray())
                pendingPredictions.Remove(entry.Key);
            var captured = request.Capture.Text;
            request.SeparateEnglishWord = captured.Length > 0 && Char.IsLetterOrDigit(captured[captured.Length - 1]);
            request.Capture.Text = String.Empty;
            pendingPredictions[request.Id] = request;
            try
            {
                string payload = wire.Serialize(new {id=request.Id, epoch=request.Epoch, kind=request.Kind, scope=request.Capture.Scope,
                    code=request.Code, options=request.Options, context=captured,
                    ascii=request.AsciiBoundary, selectionLength=request.SelectionLength,
                    selectionProof=request.SelectionProof ?? "", learnCode=request.LearnCode ?? ""});
                Console.Out.WriteLine("prediction " + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)));
                Console.Out.Flush();
            }
            catch (IOException) { pendingPredictions.Remove(request.Id); }
        }

        private string ReplyPath(PredictionRequest request)
        {
            return Path.Combine(predictionDirectory, "prediction-" + request.Id.Substring(0,16) + "-" + request.Kind + ".reply");
        }

        private async void ReceivePrediction(string encoded)
        {
            try
            {
                if (encoded.Length > 2048) return;
                var reply = wire.Deserialize<PredictionReply>(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
                PredictionRequest request;
                if (reply == null || reply.id == null || !pendingPredictions.TryGetValue(reply.id, out request)) return;
                pendingPredictions.Remove(reply.id);
                if (reply.status == "busy" || reply.status == "blocked") return;
                if (request.Focus != predictionFocus || !Regex.IsMatch(reply.status ?? "", @"\A(?:ok|empty|error)\z") ||
                    reply.words == null || reply.words.Length > 3 || !reply.words.All(PredictionWord.IsMatch) ||
                    (DateTime.UtcNow - request.Requested).TotalSeconds >= PredictionMaxWait) return;
                if (!await Task.Run(() => PredictionPolicy(request.Epoch) != null && QuickTarget.PredictionStillCurrent(request.Capture, true))) return;
                if (closing || failed || request.Focus != predictionFocus) return;
                string path = ReplyPath(request);
                var header = new[] {request.Epoch, request.Turn, request.Id, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                    request.Code.Length == 0 ? "-" : request.Code, reply.status, reply.workMs.ToString(), request.SeparateEnglishWord ? "1" : "0"};
                PredictionRequest previous;
                if (predictionReplies.TryGetValue(request.Kind, out previous))
                {
                    if (previous.Requested > request.Requested) return;
                    if (ReplyPath(previous) != path) DeletePrediction(ReplyPath(previous));
                }
                predictionReplies[request.Kind] = request;
                string temporary = path + ".new";
                try
                {
                    File.WriteAllText(temporary, String.Join("\t", header.Concat(reply.words)) + "\n", new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
                }
                finally { DeletePrediction(temporary); }
                await ExpirePrediction(request, reply.words.Length > 0);
            }
            catch (Exception) { }
        }

        private async Task ExpirePrediction(PredictionRequest request, bool checkCaret)
        {
            var end = DateTime.UtcNow.AddSeconds(PredictionTtl);
            PredictionRequest active;
            while (true)
            {
                await Task.Delay(checkCaret ? 230 : PredictionTtl * 1000);
                if (!predictionReplies.TryGetValue(request.Kind, out active) || active != request) return;
                if (DateTime.UtcNow >= end) break;
                try
                {
                    if (!await Task.Run(() => QuickTarget.PredictionStillCurrent(request.Capture, false))) break;
                }
                catch (Exception) { break; }
            }
            if (!predictionReplies.TryGetValue(request.Kind, out active) || active != request) return;
            predictionReplies.Remove(request.Kind);
            DeletePrediction(ReplyPath(request));
        }
    }
}
