// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DeadlockTools.Unity
{
    /// <summary>One import. The listener's thread makes it, the editor's main thread runs it (Jobs).</summary>
    internal sealed class ImportJob
    {
        public readonly int Id;
        public readonly PackageManifest Package;
        public readonly string Destination;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim();

        public ImportJob(int id, PackageManifest package, string destination)
        {
            Id = id;
            Package = package;
            Destination = destination;
            State = Named("queued");
        }

        /// <summary>What the app is told. Replaced as a whole, never changed, so any thread may read it.</summary>
        public volatile Dictionary<string, object> State;

        public void Start() => State = Named("running");

        public void Finish(Dictionary<string, object> result)
        {
            result["job"] = Id;
            State = result;
            Done.Set();
        }

        public void Fail(string error) => Finish(new Dictionary<string, object> { ["status"] = "failed", ["error"] = error });

        private Dictionary<string, object> Named(string status) => new Dictionary<string, object> { ["status"] = status, ["job"] = Id };
    }

    /// <summary>Plain values read on the main thread; the listener's threads never ask Unity for anything.</summary>
    internal sealed class EditorInfo
    {
        public string PluginVersion;
        public string EngineVersion;
        public string Project;
        public string ProjectFile;
    }

    /// <summary>
    /// The listener the app sends packages to. It binds 127.0.0.1 and writes its port and a random token to the
    /// connection file in the user's app-data folder. Every request must carry the token, and may only name a
    /// manifest.json, which is checked here and then queued for the main thread.
    ///
    /// Protocol 1, the same shape as the Unreal plugin's:
    ///   GET  /v1/status    {"protocol", "plugin_version", "engine_version", "project", "queued", "busy"}
    ///   POST /v1/import    {"manifest": "absolute path", "destination": "Assets/...", "wait": seconds}
    ///                      200 with the job's result, or 202 {"status": "queued", "job": id} if not done in time
    ///   GET  /v1/jobs/id   the job: {"status": "queued" | "running" | "imported" | "failed", ...}
    ///
    /// A plain socket and not HttpListener: on Windows that one can need an administrator's permission for an address.
    /// </summary>
    internal sealed class Listener
    {
        public const int Protocol = 1;
        private const int MaxHeaderBytes = 16 * 1024;
        private const int MaxBodyBytes = 16 * 1024;
        private const int MaxQueue = 4;
        private const int MaxWaitSeconds = 600;
        private const int KeptJobs = 32;
        private const int SocketTimeoutMs = 10_000;

        private readonly string connectionPath;
        private readonly EditorInfo info;
        private readonly object gate = new object();
        private readonly Queue<ImportJob> queue = new Queue<ImportJob>();
        private readonly SortedDictionary<int, ImportJob> jobs = new SortedDictionary<int, ImportJob>();
        private TcpListener server;
        private int nextJob = 1;

        /// <param name="token">The token to keep using after a script reload; null for a new one.</param>
        public Listener(string connectionPath, EditorInfo info, string token = null)
        {
            this.connectionPath = connectionPath;
            this.info = info;
            Token = token ?? NewToken();
        }

        public string Token { get; }

        public int Port { get; private set; }

        /// <summary>The main thread sets it while an import runs.</summary>
        public bool Busy
        {
            get => busy;
            set => busy = value;
        }

        private volatile bool busy;

        /// <param name="port">The port to take again after a script reload; 0, or one that is taken, gives a new one.</param>
        public void Start(int port = 0)
        {
            try
            {
                server = new TcpListener(IPAddress.Loopback, port);
                server.Start();
            }
            catch (SocketException) when (port != 0)
            {
                server = new TcpListener(IPAddress.Loopback, 0);
                server.Start();
            }

            Port = ((IPEndPoint)server.LocalEndpoint).Port;
            var accepting = server;
            new Thread(() => Accept(accepting)) { IsBackground = true, Name = "deadlock-tools-listener" }.Start();
            WriteConnectionFile();
        }

        /// <param name="keepFile">True for a script reload: the listener is back in a moment on the same port.</param>
        public void Stop(bool keepFile = false)
        {
            var stopping = Interlocked.Exchange(ref server, null);
            if (stopping == null)
            {
                return;
            }

            stopping.Stop();
            if (!keepFile)
            {
                RemoveConnectionFile();
            }

            // Anyone still waiting for a job gets an answer.
            lock (gate)
            {
                foreach (var job in jobs.Values.Where(job => !job.Done.IsSet))
                {
                    job.Fail("Unity reloaded its scripts or closed before the import ran. Send the hero again.");
                }

                queue.Clear();
            }
        }

        /// <summary>Main thread: the next queued job, or null.</summary>
        public ImportJob Take()
        {
            lock (gate)
            {
                if (queue.Count == 0)
                {
                    return null;
                }

                var job = queue.Dequeue();
                job.Start();
                return job;
            }
        }

        private void Accept(TcpListener from)
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = from.AcceptTcpClient();
                }
                catch (Exception e) when (e is SocketException || e is ObjectDisposedException || e is InvalidOperationException)
                {
                    return; // stopped
                }

                new Thread(() => Serve(client)) { IsBackground = true, Name = "deadlock-tools-request" }.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = client.SendTimeout = SocketTimeoutMs;
                    using var stream = client.GetStream();
                    var request = Request.Read(stream, MaxHeaderBytes, MaxBodyBytes, out var problem);
                    var (code, body) = request == null ? (400, Error(problem)) : Answer(request);
                    Reply(stream, code, body);
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException)
                {
                    // The app went away; nobody is left to tell.
                }
            }
        }

        private (int Code, Dictionary<string, object> Body) Answer(Request request)
        {
            // The right Host (no DNS rebinding), no web pages (Origin), and the token.
            request.Headers.TryGetValue("host", out var host);
            if (host != $"127.0.0.1:{Port}" && host != $"localhost:{Port}")
            {
                return (403, Error("Wrong Host header."));
            }

            if (request.Headers.ContainsKey("origin"))
            {
                return (403, Error("Requests from web pages are refused."));
            }

            request.Headers.TryGetValue("authorization", out var given);
            if (!SameText(given ?? "", $"Bearer {Token}"))
            {
                return (401, Error("Missing or wrong token. Read it from the connection file."));
            }

            const string jobPath = "/v1/jobs/";
            if (request.Method == "GET" && request.Path == "/v1/status")
            {
                lock (gate)
                {
                    return (200, new Dictionary<string, object>
                    {
                        ["protocol"] = Protocol,
                        ["plugin_version"] = info.PluginVersion,
                        ["engine_version"] = info.EngineVersion,
                        ["project"] = info.Project,
                        ["queued"] = queue.Count,
                        ["busy"] = Busy,
                    });
                }
            }

            if (request.Method == "GET" && request.Path.StartsWith(jobPath, StringComparison.Ordinal))
            {
                lock (gate)
                {
                    return int.TryParse(request.Path.Substring(jobPath.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && jobs.TryGetValue(id, out var job)
                        ? (200, job.State)
                        : (404, Error("No such job."));
                }
            }

            if (request.Method == "POST" && request.Path == "/v1/import")
            {
                return Import(request);
            }

            return request.Method == "GET" || request.Method == "POST" ? (404, Error("Unknown address.")) : (405, Error("Method not allowed."));
        }

        private (int, Dictionary<string, object>) Import(Request request)
        {
            request.Headers.TryGetValue("content-type", out var type);
            if (!string.Equals((type ?? "").Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
            {
                return (415, Error("Send application/json."));
            }

            Dictionary<string, object> body;
            try
            {
                body = Json.Parse(request.Body) as Dictionary<string, object>;
            }
            catch (FormatException)
            {
                body = null;
            }

            if (body == null)
            {
                return (400, Error("The body must be a JSON object."));
            }

            PackageManifest package;
            string destination;
            try
            {
                body.TryGetValue("destination", out var wanted);
                destination = Names.CleanDestination(wanted is null || wanted is string ? (string)wanted : throw new ArgumentException("destination must be text."));
                body.TryGetValue("manifest", out var manifest);
                package = PackageManifest.Load(manifest as string);
            }
            catch (Exception e) when (e is ArgumentException || e is ManifestException)
            {
                return (400, new Dictionary<string, object> { ["status"] = "failed", ["error"] = e.Message });
            }

            var wait = 60.0;
            if (body.TryGetValue("wait", out var given))
            {
                wait = given is long whole ? whole : given is double real ? real : -1;
                if (!(wait >= 0))
                {
                    return (400, Error("wait must be a number of seconds."));
                }
            }

            ImportJob job;
            lock (gate)
            {
                if (server == null)
                {
                    return (503, Error("Unity is reloading its scripts; try again in a moment."));
                }

                if (queue.Count >= MaxQueue)
                {
                    return (503, Error("Unity is busy with other imports; try again in a moment."));
                }

                job = new ImportJob(nextJob++, package, destination);
                queue.Enqueue(job);
                jobs[job.Id] = job;
                while (jobs.Count > KeptJobs)
                {
                    jobs.Remove(jobs.Keys.First());
                }
            }

            var done = job.Done.Wait(TimeSpan.FromSeconds(Math.Min(wait, MaxWaitSeconds)));
            return (done ? 200 : 202, job.State);
        }

        private static Dictionary<string, object> Error(string text) => new Dictionary<string, object> { ["error"] = text };

        private static void Reply(Stream to, int code, Dictionary<string, object> payload)
        {
            var body = Encoding.UTF8.GetBytes(Json.Write(payload));
            var head = $"HTTP/1.1 {code} {(code < 400 ? "OK" : "Refused")}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n" +
                "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(head).Concat(body).ToArray();
            to.Write(bytes, 0, bytes.Length);
            to.Flush();
        }

        private static string NewToken()
        {
            var bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }

            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>Takes the same time wherever the texts differ.</summary>
        private static bool SameText(string a, string b)
        {
            var difference = a.Length ^ b.Length;
            for (var i = 0; i < a.Length; i++)
            {
                difference |= a[i] ^ b[i % b.Length];
            }

            return difference == 0;
        }

        private void WriteConnectionFile()
        {
            using var process = Process.GetCurrentProcess();
            Directory.CreateDirectory(Path.GetDirectoryName(connectionPath));
            var temporary = $"{connectionPath}.{process.Id}.tmp";
            File.WriteAllText(temporary, Json.Write(new Dictionary<string, object>
            {
                ["protocol"] = Protocol,
                ["port"] = Port,
                ["token"] = Token,
                ["pid"] = process.Id,
                ["plugin_version"] = info.PluginVersion,
                ["engine_version"] = info.EngineVersion,
                ["project"] = info.Project,
                ["project_file"] = info.ProjectFile,
                ["started_utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            }));

            // One step, so the app never reads half a file.
            if (File.Exists(connectionPath))
            {
                File.Replace(temporary, connectionPath, null);
            }
            else
            {
                File.Move(temporary, connectionPath);
            }
        }

        /// <summary>Removes the file only while it is still ours: an editor opened later may have replaced it.</summary>
        private void RemoveConnectionFile()
        {
            try
            {
                if (Json.Parse(File.ReadAllText(connectionPath)) is Dictionary<string, object> file
                    && file.TryGetValue("token", out var token) && token is string text && SameText(text, Token))
                {
                    File.Delete(connectionPath);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
            }
        }

        /// <summary>One HTTP request, read whole.</summary>
        private sealed class Request
        {
            public string Method;
            public string Path;
            public string Body = "";
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public static Request Read(Stream from, int maxHeader, int maxBody, out string problem)
            {
                problem = "The request is not HTTP.";
                var received = new MemoryStream();
                var chunk = new byte[4096];
                int end;
                while ((end = HeaderEnd(received)) < 0)
                {
                    var read = received.Length > maxHeader ? 0 : from.Read(chunk, 0, chunk.Length);
                    if (read == 0)
                    {
                        return null;
                    }

                    received.Write(chunk, 0, read);
                }

                var lines = Encoding.ASCII.GetString(received.GetBuffer(), 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
                var first = lines[0].Split(' ');
                if (first.Length != 3)
                {
                    return null;
                }

                var request = new Request { Method = first[0], Path = first[1] };
                foreach (var line in lines.Skip(1))
                {
                    var colon = line.IndexOf(':');
                    if (colon > 0)
                    {
                        request.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                    }
                }

                if (request.Method != "POST")
                {
                    return request;
                }

                if (!request.Headers.TryGetValue("content-length", out var sized)
                    || !int.TryParse(sized, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length > maxBody)
                {
                    problem = $"A body needs a Content-Length of at most {maxBody} bytes.";
                    return null;
                }

                while (received.Length < end + 4 + length)
                {
                    var read = from.Read(chunk, 0, chunk.Length);
                    if (read == 0)
                    {
                        problem = "The body is shorter than its Content-Length.";
                        return null;
                    }

                    received.Write(chunk, 0, read);
                }

                request.Body = Encoding.UTF8.GetString(received.GetBuffer(), end + 4, length);
                return request;
            }

            private static int HeaderEnd(MemoryStream received)
            {
                var bytes = received.GetBuffer();
                for (var i = 0; i + 3 < received.Length; i++)
                {
                    if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n')
                    {
                        return i;
                    }
                }

                return -1;
            }
        }
    }
}
