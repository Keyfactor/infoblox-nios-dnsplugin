using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace Keyfactor.DnsProvider.Infoblox.Tests
{
    /// <summary>
    /// In-memory stand-in for the Infoblox WAPI endpoints the plugin uses:
    /// zone_auth lookup and record:txt search, create and delete.
    /// </summary>
    internal sealed class FakeWapi : HttpMessageHandler
    {
        internal sealed class Record
        {
            public string Ref { get; set; }
            public string Name { get; set; }
            public string Text { get; set; }
            public string View { get; set; }
            public string Comment { get; set; }
        }

        private int _next;
        public HashSet<string> Zones { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<Record> Records { get; } = new List<Record>();
        public List<string> Deleted { get; } = new List<string>();
        public List<string> Requests { get; } = new List<string>();
        public List<Uri> RequestUris { get; } = new List<Uri>();

        /// <summary>When set, POST responses omit the new record's reference.</summary>
        public bool OmitRefOnCreate { get; set; }

        public Record Add(string name, string text, string comment = null, string view = "default")
        {
            var r = new Record { Ref = $"record:txt/ZG5z{++_next}:{name}/{view}", Name = name, Text = text, Comment = comment, View = view };
            Records.Add(r);
            return r;
        }

        public IEnumerable<Record> At(string name) =>
            Records.Where(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri.AbsolutePath);
            var object_ = path.Substring(path.IndexOf("/wapi/v", StringComparison.Ordinal));
            object_ = object_.Substring(object_.IndexOf('/', "/wapi/v".Length) + 1);
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            Requests.Add($"{request.Method} {object_}{request.RequestUri.Query}");
            RequestUris.Add(request.RequestUri);

            if (request.Method == HttpMethod.Get && object_ == "zone_auth")
            {
                var fqdn = query["fqdn"];
                return Json(Zones.Contains(fqdn) ? $"[{{\"_ref\":\"zone_auth/x:{fqdn}/default\",\"fqdn\":\"{fqdn}\"}}]" : "[]");
            }

            if (request.Method == HttpMethod.Get && object_ == "record:txt")
            {
                var view = query["view"];
                var withComment = (query["_return_fields+"] ?? "").Contains("comment");
                var rows = At(query["name"]).Where(r => view == null || r.View == view).Select(r =>
                {
                    var d = new Dictionary<string, string> { ["_ref"] = r.Ref, ["name"] = r.Name, ["text"] = r.Text, ["view"] = r.View };
                    if (withComment && r.Comment != null) d["comment"] = r.Comment;
                    return d;
                });
                return Json(JsonSerializer.Serialize(rows));
            }

            if (request.Method == HttpMethod.Post && object_ == "record:txt")
            {
                using var doc = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
                var root = doc.RootElement;
                var r = Add(
                    root.GetProperty("name").GetString(),
                    root.GetProperty("text").GetString(),
                    root.TryGetProperty("comment", out var c) ? c.GetString() : null,
                    root.TryGetProperty("view", out var v) ? v.GetString() : "default");
                return Json(OmitRefOnCreate ? "{}" : JsonSerializer.Serialize(r.Ref), HttpStatusCode.Created);
            }

            if (request.Method == HttpMethod.Delete && object_.StartsWith("record:txt/", StringComparison.Ordinal))
            {
                var r = Records.FirstOrDefault(x => x.Ref == object_);
                if (r == null)
                    return Json("{\"Error\":\"AdmConDataNotFoundError\"}", HttpStatusCode.NotFound);
                Records.Remove(r);
                Deleted.Add(r.Ref);
                return Json(JsonSerializer.Serialize(r.Ref));
            }

            return Json("{\"Error\":\"unexpected request\"}", HttpStatusCode.BadRequest);
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
