using System;
using System.IO;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    internal sealed partial class VaultWindow
    {
        private FileSystemWatcher inputRequests;
        private FileSystemWatcher candidateRequests;
        private CandidateMotion candidateMotion;

        private void StartInputRequests()
        {
            string directory = Environment.GetEnvironmentVariable("LUMA_INPUT_DIR");
            if (String.IsNullOrEmpty(directory)) return;
            try
            {
                Directory.CreateDirectory(directory);
                inputRequests = new FileSystemWatcher(directory, "fill.request") { NotifyFilter = NotifyFilters.FileName };
                inputRequests.Created += ReceiveInputRequest;
                inputRequests.Renamed += ReceiveInputRequest;
                DiscardInputRequest(Path.Combine(directory, "fill.request"));
                inputRequests.EnableRaisingEvents = true;
                // Warm the hidden composition target before a first keystroke.
                candidateMotion = new CandidateMotion();
                candidateRequests = new FileSystemWatcher(directory, "candidate*.request") { NotifyFilter = NotifyFilters.FileName };
                candidateRequests.Created += ReceiveCandidateRequest;
                candidateRequests.Renamed += ReceiveCandidateRequest;
                DiscardInputRequest(Path.Combine(directory, "candidate.request"));
                DiscardInputRequest(Path.Combine(directory, "candidate-warm.request"));
                candidateRequests.EnableRaisingEvents = true;
            }
            catch (IOException) { StopInputRequests(); }
            catch (UnauthorizedAccessException) { StopInputRequests(); }
        }

        private void StopInputRequests()
        {
            if (inputRequests != null) inputRequests.Dispose();
            inputRequests = null;
            if (candidateRequests != null) candidateRequests.Dispose();
            candidateRequests = null;
            if (candidateMotion != null) candidateMotion.Dispose();
            candidateMotion = null;
        }

        private void ReceiveCandidateRequest(object sender, FileSystemEventArgs request)
        {
            if (request.Name != "candidate.request" && request.Name != "candidate-warm.request") return;
            var received = System.Diagnostics.Stopwatch.StartNew();
            IntPtr editor = QuickTarget.GetForegroundWindow();
            int from, row, count;
            if (!ReadCandidatePosition(request.FullPath, out from, out row, out count) || editor == IntPtr.Zero) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (closing || failed || received.ElapsedMilliseconds > 180 ||
                        QuickTarget.GetForegroundWindow() != editor || !CandidateMotion.Allowed()) return;
                    if (candidateMotion != null) candidateMotion.Begin(editor);
                }));
            }
            catch (InvalidOperationException) { }
        }

        private static bool ReadCandidatePosition(string path, out int from, out int row, out int count)
        {
            from = row = count = 0;
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None,
                                                   16, FileOptions.DeleteOnClose))
                {
                    double age = (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalMilliseconds;
                    if (stream.Length != 3 || age < -1000 || age > 350) return false;
                    int first = stream.ReadByte(), second = stream.ReadByte(), third = stream.ReadByte();
                    if (first == 'p' && second == 'r' && third == 'e') return true;
                    from = first - '0';
                    row = second - '0';
                    count = third - '0';
                    return count >= 1 && count <= 9 && from >= 0 && from < count && row >= 0 && row < count;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static bool DiscardInputRequest(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                using (var request = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
                {
                    double age = (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds;
                    bool fresh = request.Length == 0 && age >= -1 && age <= 2;
                    File.Delete(path);
                    return fresh;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private void ReceiveInputRequest(object sender, FileSystemEventArgs request)
        {
            IntPtr destination = QuickTarget.GetForegroundWindow();
            if (!DiscardInputRequest(request.FullPath) || destination == IntPtr.Zero) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (!closing && !failed && pending == PendingRequest.None &&
                        destination == QuickTarget.GetForegroundWindow())
                    {
                        // Local extensions can open the owner picker. Only the Windows
                        // hotkey can use a previously remembered direct-fill decision.
                        OpenFill(destination, "", false, false, fromInputMethod: true);
                    }
                }));
            }
            catch (InvalidOperationException) { }
        }
    }
}
