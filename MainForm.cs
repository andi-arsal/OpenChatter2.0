using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Microsoft.Web.WebView2.Core;
using System.Net.Http;
using System.Linq;
using System.Diagnostics;

namespace OpenChatter2._0
{
    public partial class MainForm : Form
    {
        private HttpListener listener;
        private string googleApiKey = "";
        private string googleCX = "";

        public MainForm()
        {
            InitializeComponent();
        }

        public class SearchRequest
        {
            public string action { get; set; }
            public string query { get; set; }
            public string model { get; set; }
        }

        public class AppSettings
        {
            public string GoogleAPIKey { get; set; }
            public string GoogleCX { get; set; }
        }

        private async Task<string>GoogleSearch(string query)
        {
            string url =  
                $"https://www.googleapis.com/customsearch/v1?q={Uri.EscapeDataString(query)}&key={googleApiKey}&cx={googleCX}";
            using (HttpClient client = new HttpClient())
            {
                return await client.GetStringAsync(url);
            }
        }

        public void LoadSettings()
        {
            try
            {
                string file = Path.Combine(Application.StartupPath,"settings.json");
                if (!File.Exists(file))
                    return;
                string json = File.ReadAllText(file);
                AppSettings settings = JsonConvert.DeserializeObject<AppSettings>(json);
                googleApiKey = settings.GoogleAPIKey;
                googleCX = settings.GoogleCX;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message,"Settings Error");
            }
        }
        private string BuildPrompt(string question,string googleResult)
        {
            return
            $@"Jawab pertanyaan pengguna berdasarkan
            hasil pencarian Google berikut.
            PERTANYAAN: {question}
            HASIL GOOGLE: {googleResult}
            Berikan jawaban yang rapi,
            ringkas dan sertakan sumber link di akhir jawaban sebagai sumber referensi!";
        }
        private async Task<string> AskOllama(string model,string prompt)
        {
            using (HttpClient client = new HttpClient())
            {
                var body = new
                {
                    model = model,
                    prompt = prompt,
                    stream = false
                };

                string json = JsonConvert.SerializeObject(body);
                StringContent content = new StringContent(json,Encoding.UTF8, "application/json");
                HttpResponseMessage response = await client.PostAsync
                    ("http://localhost:11434/api/generate", content);
                string result = await response.Content.ReadAsStringAsync();
                JObject obj = JObject.Parse(result);
                return obj["response"]?.ToString() ?? "";
            }
        }
        private async Task StartServer()
        {
            listener = new HttpListener();
            listener.Prefixes.Add("http://localhost:8080/");
            listener.Start();
            while (listener.IsListening)
            {
                var context = await listener.GetContextAsync();
                string requestPath = context.Request.Url.AbsolutePath;
                // CHAT ENDPOINT
                if (requestPath == "/chat")
                {
                    // nanti proses chat di sini
                    string responseText = "Chat endpoint active";
                    byte[] chatBuffer = Encoding.UTF8.GetBytes(responseText);
                    await context.Response.OutputStream
                        .WriteAsync(chatBuffer,0,chatBuffer.Length);
                    context.Response.Close();
                    continue;
                }

                // FILE STATIC
                if (requestPath == "/")  requestPath = "/main.html";
                string filePath =
                    Path.Combine(Application.StartupPath,"runtimes/www",
                    requestPath.TrimStart('/')
                    );

                if (!File.Exists(filePath))
                {
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                    continue;
                }

                string extension =
                    Path.GetExtension(filePath).ToLower();

                switch (extension)
                {
                    case ".html":
                        context.Response.ContentType = "text/html";
                        break;

                    case ".css":
                        context.Response.ContentType = "text/css";
                        break;

                    case ".js":
                        context.Response.ContentType ="application/javascript";
                        break;

                    case ".png":
                        context.Response.ContentType ="image/png";
                        break;

                    case ".jpg":
                    case ".jpeg":
                        context.Response.ContentType = "image/jpeg";
                        break;

                    default:
                        context.Response.ContentType ="application/octet-stream";
                        break;
                }

                byte[] buffer =File.ReadAllBytes(filePath);
                context.Response.ContentLength64 = buffer.Length;

                await context.Response.OutputStream
                    .WriteAsync(
                        buffer,0,
                        buffer.Length,
                        CancellationToken.None
                    );
                context.Response.Close();
            }
        }

        private async void CoreWebView2_WebMessageReceived(object sender,CoreWebView2WebMessageReceivedEventArgs e)
        {
            string raw = e.TryGetWebMessageAsString();
            if (raw.Contains("openurl"))
            {
                dynamic data = JsonConvert.DeserializeObject(raw);
                string url =  data.url;
                Process.Start(new ProcessStartInfo(url)
                    {
                        UseShellExecute = true
                    });
                return;
            }
            try
            {
                SearchRequest req = JsonConvert.DeserializeObject<SearchRequest>(raw);
                if (req.action == "search")
                {
                    // =======================
                    // GOOGLE SEARCH PLATFORM
                    // =======================  
                    if (string.IsNullOrWhiteSpace(googleApiKey) ||string.IsNullOrWhiteSpace(googleCX))
                    {
                        MessageBox.Show("Google API Key or CX not set." );
                        return;
                    }
                    await webView21.CoreWebView2.ExecuteScriptAsync("updateLastAIMessage('🔍 Searching Google...');");
                    string googleJson = await GoogleSearch(req.query);
                    await webView21.CoreWebView2.ExecuteScriptAsync("updateLastAIMessage('📚 References found...');");
                    JObject root =  JObject.Parse(googleJson );
                    StringBuilder sb =new StringBuilder();
                    foreach (var item in root["items"].Take(5))
                    {
                        sb.AppendLine(item["title"].ToString());
                        sb.AppendLine(item["snippet"].ToString());
                        sb.AppendLine(item["link"].ToString());
                        sb.AppendLine();
                    }
                    string prompt = BuildPrompt(req.query, sb.ToString());
                    await Task.Delay(500);
                    await webView21.CoreWebView2.ExecuteScriptAsync("updateLastAIMessage('🧠 Generating answer...');");
                    string answer =await AskOllama( req.model,prompt);
                    string safeAnswer = JsonConvert.SerializeObject(answer);
                    await webView21.CoreWebView2.ExecuteScriptAsync($"receiveSearchResult({safeAnswer});");
                }
            }
            catch{}
            string action = e.TryGetWebMessageAsString();
            if (action == "newchat")
            {
                DialogResult result =
                    MessageBox.Show(
                        "Clear chat data?",
                        "Open Chatter",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question
                    );

                if (result == DialogResult.Yes)
                {
                    await webView21.CoreWebView2.ExecuteScriptAsync("clearChat();");
                }
            }
        }

        private async void Form1_Load(object sender,EventArgs e)
        {
            LoadSettings();
            string dataFolder =Path.Combine(Application.StartupPath,"htdata");
            var env = await CoreWebView2Environment.CreateAsync(null,dataFolder);
            await webView21.EnsureCoreWebView2Async(env);
            webView21.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
            webView21.CoreWebView2.NavigationStarting += CoreWebView2_NavigationStarting;
            webView21.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            webView21.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
            webView21.CoreWebView2.Settings.IsZoomControlEnabled = false;
            /*-- ubah ke true jika ingin masuk ke Developer Mode -- */
            //webView21.CoreWebView2.Settings.AreDevToolsEnabled = false;

            _ = Task.Run(StartServer);
            await Task.Delay(500);
            webView21.Source = new Uri("http://localhost:8080");
            /* -- buat jaga2 kalau ada error dari parse js lagi -- */
            //webView21.CoreWebView2.OpenDevToolsWindow();
        }
        private void CoreWebView2_NavigationStarting( object sender,CoreWebView2NavigationStartingEventArgs e)
        {
            string url = e.Uri;
            if (url.StartsWith("http://localhost:8080"))
                return;

            if (
                url.StartsWith("http://") ||
                url.StartsWith("https://")
            )
            {
                e.Cancel = true;
                Process.Start(
                    new ProcessStartInfo(url)
                    {
                        UseShellExecute = true
                    }
                );
            }
        }
        protected override void OnFormClosing(FormClosingEventArgs e)   
        {
            listener?.Stop();
            listener?.Close();
            base.OnFormClosing(e);
        }

        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Application.Exit();
        }

        private void reloadToolStripMenuItem_Click(object sender, EventArgs e)
        {
            webView21.Reload();
        }

        private void aboutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Form2_About frmAbout = new Form2_About();
            frmAbout.ShowDialog();
        }

        private void settingsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            settings set = new settings();
            if (set.ShowDialog() == DialogResult.OK)
            {
                LoadSettings();
            }
        }
    }
}