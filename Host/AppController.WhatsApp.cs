using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OpenChatter2._0.Core;

namespace OpenChatter2._0.Host
{
    // Perintah "wa.*" untuk dialog WhatsApp API.
    internal sealed partial class AppController
    {
        private const int WaMaxLength = 1000;

        private WhatsAppBridge waBridge;
        private WhatsAppAssistant waAssistant;

        private void StartWhatsApp()
        {
            waBridge = new WhatsAppBridge(() => settings);
            waAssistant = new WhatsAppAssistant(waBridge, engine, () => settings);
            waAssistant.Start();
        }

        private void DisposeWhatsApp()
        {
            waAssistant.Dispose();
            waBridge.Dispose();
        }

        private async Task<object> HandleWhatsAppAsync(string command, JObject args)
        {
            switch (command)
            {
                case "wa.settings": return WhatsAppView();
                case "wa.save":
                    SaveWhatsApp(args);
                    return WhatsAppView();
                case "wa.status": return await WhatsAppStatusAsync();
                case "wa.start":
                    RequireWhatsApp();
                    await waBridge.StartAsync();
                    return await WhatsAppStatusAsync();
                case "wa.stop":
                    waBridge.Stop();
                    return await WhatsAppStatusAsync();
                case "wa.logout":
                    await waBridge.LogoutAsync();
                    return null;
                case "wa.send":
                    await SendWhatsAppAsync((string)args["number"], (string)args["name"], (string)args["message"], "manual");
                    return null;
                case "wa.test":
                    {
                        string number = (string)args["number"];
                        if (string.IsNullOrWhiteSpace(number))
                            number = (await waBridge.StatusAsync())?.Number;
                        await SendWhatsAppAsync(number, "", L.T("wa.testMessage", DateTime.Now.ToString("g")), "test");
                        return null;
                    }
                case "wa.log":
                    return WhatsAppLog.Read().Select(e => new
                    {
                        time = e.Time, number = e.Number, name = e.Name, kind = e.Kind, ok = e.Ok, error = e.Error,
                        rule = e.Rule, model = e.Model
                    }).ToList();
                default:
                    throw new InvalidOperationException(L.T("err.unknownCommand", command));
            }
        }

        private void RequireWhatsApp()
        {
            if (!settings.WhatsApp.Enabled)
                throw new InvalidOperationException(L.T("wa.disabled"));
        }

        private object WhatsAppView()
        {
            var w = settings.WhatsApp;
            return new
            {
                enabled = w.Enabled, port = w.Port, countryCode = w.CountryCode, assistant = w.Assistant,
                instructions = w.Instructions, onlyAllowed = w.OnlyAllowed, allowList = w.AllowList,
                ignoreList = w.IgnoreList, pauseMinutes = w.PauseMinutes, maxPerHour = w.MaxPerHour,
                model = w.Model,
                models = ScanModels().Select(m => new { path = m.Path, name = m.Name }).ToList(),
                rules = (w.Rules ?? new List<WhatsAppRule>()).Select(r => new
                {
                    name = r.Name, keywords = r.Keywords, when = r.When, instructions = r.Instructions, model = r.Model
                }).ToList()
            };
        }

        /// <summary>Hanya kunci yang dikirim yang diubah, karena tiap tab menyimpan bagiannya sendiri.</summary>
        private void SaveWhatsApp(JObject args)
        {
            var w = settings.WhatsApp;
            bool wasEnabled = w.Enabled;
            int oldPort = w.Port;

            if (args["port"] != null)
            {
                int port = (int?)args["port"] ?? 0;
                if (port < 1024 || port > 65535)
                    throw new ArgumentException(L.T("wa.badPort"));
                w.Port = port;
            }
            if (args["countryCode"] != null)
            {
                string code = ((string)args["countryCode"] ?? "").Trim().TrimStart('+');
                if (code.Length < 1 || code.Length > 4 || !code.All(char.IsDigit))
                    throw new ArgumentException(L.T("wa.badCountry"));
                w.CountryCode = code;
            }
            if (args["enabled"] != null) w.Enabled = (bool)args["enabled"];
            if (args["assistant"] != null) w.Assistant = (bool)args["assistant"];
            if (args["instructions"] != null) w.Instructions = Clip(((string)args["instructions"] ?? "").Trim(), 4000);
            if (args["onlyAllowed"] != null) w.OnlyAllowed = (bool)args["onlyAllowed"];
            if (args["allowList"] != null) w.AllowList = Clip(((string)args["allowList"] ?? "").Trim(), 4000);
            if (args["ignoreList"] != null) w.IgnoreList = Clip(((string)args["ignoreList"] ?? "").Trim(), 4000);
            if (args["pauseMinutes"] != null)
                w.PauseMinutes = Math.Max(0, Math.Min(1440, (int?)args["pauseMinutes"] ?? 30));
            if (args["maxPerHour"] != null)
                w.MaxPerHour = Math.Max(1, Math.Min(60, (int?)args["maxPerHour"] ?? 15));
            if (args["model"] != null || args["rules"] != null)
            {
                // Path model hanya boleh salah satu file di folder model.
                var known = ScanModels().Select(m => m.Path).ToList();
                Func<JToken, string> model = value => known.FirstOrDefault(p => p == (string)value) ?? "";
                if (args["model"] != null)
                    w.Model = model(args["model"]);
                var rules = args["rules"] as JArray;
                if (rules != null)
                    w.Rules = rules.Take(10).Select((r, i) =>
                    {
                        string name = Clip(((string)r["name"] ?? "").Trim(), 60);
                        return new WhatsAppRule
                        {
                            Name = name.Length > 0 ? name : L.T("wa.ruleDefaultName", i + 1),
                            Keywords = Clip(((string)r["keywords"] ?? "").Trim(), 500),
                            When = Clip(((string)r["when"] ?? "").Trim(), 300),
                            Instructions = Clip(((string)r["instructions"] ?? "").Trim(), 2000),
                            Model = model(r["model"])
                        };
                    }).ToList();
            }
            settings.Save();

            if ((wasEnabled && !w.Enabled) || oldPort != w.Port)
                waBridge.Stop();
        }

        private async Task<object> WhatsAppStatusAsync()
        {
            var w = settings.WhatsApp;
            var status = w.Enabled ? await waBridge.StatusAsync() : null;
            byte[] qr = status != null && status.HasQr ? await waBridge.QrAsync() : null;
            return new
            {
                enabled = w.Enabled,
                assistant = w.Assistant,
                modelReady = engine.IsReady,
                hasExe = WhatsAppBridge.FindExe() != null,
                running = status != null,
                loggedIn = status != null && status.LoggedIn,
                connected = status != null && status.Connected,
                number = status?.Number ?? "",
                qr = qr == null ? null : "data:image/png;base64," + Convert.ToBase64String(qr)
            };
        }

        private async Task SendWhatsAppAsync(string rawNumber, string name, string message, string kind)
        {
            RequireWhatsApp();
            string number = WhatsAppBridge.NormalizeNumber(rawNumber, settings.WhatsApp.CountryCode);
            if (number == null)
                throw new ArgumentException(L.T("wa.badNumber"));
            message = (message ?? "").Trim();
            if (message.Length == 0)
                throw new ArgumentException(L.T("err.emptyMessage"));
            if (message.Length > WaMaxLength)
                throw new ArgumentException(L.T("wa.tooLong", WaMaxLength));
            name = Clip((name ?? "").Trim(), 100);

            try
            {
                if (WhatsAppBridge.FindExe() != null)
                    await waBridge.StartAsync();
                await waBridge.SendAsync(number, message);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.IO.IOException)
            {
                WhatsAppLog.Add(number, name, kind, ex.Message);
                throw;
            }
            WhatsAppLog.Add(number, name, kind, null);
        }
    }
}
