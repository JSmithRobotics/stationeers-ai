using System;
using System.Collections;
using System.Text;
using Newtonsoft.Json;
using UnityEngine.Networking;

namespace StationeersAiMod
{
    public class CompanionClient
    {
        private readonly Func<string> _baseUrlProvider;

        public CompanionClient(Func<string> baseUrlProvider)
        {
            _baseUrlProvider = baseUrlProvider;
        }

        private string Url(string path) => _baseUrlProvider().TrimEnd('/') + path;

        public IEnumerator CheckHealth(Action<HealthResponse, string> callback)
        {
            using (var req = UnityWebRequest.Get(Url("/api/health")))
            {
                req.timeout = 5;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    callback?.Invoke(null, req.error);
                    yield break;
                }

                try
                {
                    var resp = JsonConvert.DeserializeObject<HealthResponse>(req.downloadHandler.text);
                    callback?.Invoke(resp, null);
                }
                catch (Exception e)
                {
                    callback?.Invoke(null, e.Message);
                }
            }
        }

        public IEnumerator GetModels(Action<ModelsResponse, string> callback)
        {
            using (var req = UnityWebRequest.Get(Url("/api/models")))
            {
                req.timeout = 10;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    callback?.Invoke(null, req.error);
                    yield break;
                }

                try
                {
                    var resp = JsonConvert.DeserializeObject<ModelsResponse>(req.downloadHandler.text);
                    callback?.Invoke(resp, null);
                }
                catch (Exception e)
                {
                    callback?.Invoke(null, e.Message);
                }
            }
        }

        public IEnumerator GetUsage(Action<UsageResponse, string> callback)
        {
            using (var req = UnityWebRequest.Get(Url("/api/usage")))
            {
                req.timeout = 15;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    callback?.Invoke(null, req.error);
                    yield break;
                }

                try
                {
                    var resp = JsonConvert.DeserializeObject<UsageResponse>(req.downloadHandler.text);
                    callback?.Invoke(resp, null);
                }
                catch (Exception e)
                {
                    callback?.Invoke(null, e.Message);
                }
            }
        }

        public IEnumerator SearchLibrary(string query, int limit, bool includeCode, Action<LibrarySearchResponse, string> callback)
        {
            string q = Uri.EscapeDataString(query ?? "");
            string url = Url($"/api/library?q={q}&limit={limit}&include_code={(includeCode ? "true" : "false")}");
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 10;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    callback?.Invoke(null, req.error);
                    yield break;
                }

                try
                {
                    var resp = JsonConvert.DeserializeObject<LibrarySearchResponse>(req.downloadHandler.text);
                    callback?.Invoke(resp, null);
                }
                catch (Exception e)
                {
                    callback?.Invoke(null, e.Message);
                }
            }
        }

        public IEnumerator Simulate(SimulationRequest payload, Action<SimulationSummary, string> callback)
        {
            var json = JsonConvert.SerializeObject(payload);
            var body = Encoding.UTF8.GetBytes(json);

            using (var req = new UnityWebRequest(Url("/api/simulate"), "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.timeout = 15;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    callback?.Invoke(null, req.error + " " + req.downloadHandler?.text);
                    yield break;
                }

                try
                {
                    var resp = JsonConvert.DeserializeObject<SimulationSummary>(req.downloadHandler.text);
                    callback?.Invoke(resp, null);
                }
                catch (Exception e)
                {
                    callback?.Invoke(null, e.Message);
                }
            }
        }

        public IEnumerator SendChat(ChatRequest payload, Action<ChatResponse, string> callback)
        {
            var json = JsonConvert.SerializeObject(payload);
            var body = Encoding.UTF8.GetBytes(json);

            using (var req = new UnityWebRequest(Url("/api/chat"), "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.timeout = 180;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    callback?.Invoke(null, req.error + " " + req.downloadHandler?.text);
                    yield break;
                }

                try
                {
                    var resp = JsonConvert.DeserializeObject<ChatResponse>(req.downloadHandler.text);
                    callback?.Invoke(resp, null);
                }
                catch (Exception e)
                {
                    callback?.Invoke(null, e.Message);
                }
            }
        }

        public IEnumerator SyncStationpedia(StationpediaDump dump, Action<StationpediaImportResponse, string> callback)
        {
            var json = JsonConvert.SerializeObject(dump);
            var body = Encoding.UTF8.GetBytes(json);

            using (var req = new UnityWebRequest(Url("/api/stationpedia/import"), "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.timeout = 60;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    callback?.Invoke(null, req.error + " " + req.downloadHandler?.text);
                    yield break;
                }

                try
                {
                    var resp = JsonConvert.DeserializeObject<StationpediaImportResponse>(req.downloadHandler.text);
                    callback?.Invoke(resp, null);
                }
                catch (Exception e)
                {
                    callback?.Invoke(null, e.Message);
                }
            }
        }

        public IEnumerator ResetSession(string sessionId, Action<bool, string> callback)
        {
            var json = JsonConvert.SerializeObject(new ResetSessionRequest { SessionId = sessionId });
            var body = Encoding.UTF8.GetBytes(json);

            using (var req = new UnityWebRequest(Url("/api/session/reset"), "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.timeout = 10;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    callback?.Invoke(false, req.error);
                    yield break;
                }

                callback?.Invoke(true, null);
            }
        }
    }
}
