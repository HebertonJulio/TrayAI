using System.Drawing;
using System.Drawing.Imaging;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace TrayAI;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }
}

internal sealed class TrayApplicationContext : ApplicationContext
{
    private const int WM_HOTKEY = 0x0312;
    private const int MOD_ALT = 0x0001;
    private const int MOD_CONTROL = 0x0002;
    private readonly NotifyIcon tray;
    private readonly HotkeyWindow hotkeyWindow;
    private readonly List<byte[]> screenshots = new();
    private string lastResult = "";
    private bool busy;

    public TrayApplicationContext()
    {
        tray = new NotifyIcon
        {
            Icon = CreateClockIcon(),
            Text = "TrayAI — iniciando",
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip()
        };
        tray.ContextMenuStrip.Items.Add("Ver atalhos", null, (_, _) => ShowShortcuts());
        tray.ContextMenuStrip.Items.Add("Verificar prontidão", null, async (_, _) => await CheckReady());
        tray.ContextMenuStrip.Items.Add("Sair", null, (_, _) => ExitThread());

        hotkeyWindow = new HotkeyWindow(HandleHotkey);
        Register(0, Keys.D0);
        Register(1, Keys.D1);
        Register(2, Keys.D2);
        Register(3, Keys.D3);
        Register(4, Keys.D4);

        tray.Text = "TrayAI — pronto";
        tray.ShowBalloonTip(1800, "TrayAI", "Executando em segundo plano. Ctrl+Alt+4 verifica a prontidão.", ToolTipIcon.Info);
    }

    private void Register(int id, Keys key)
    {
        if (!Native.RegisterHotKey(hotkeyWindow.Handle, id, MOD_CONTROL | MOD_ALT, (uint)key))
            tray.ShowBalloonTip(3000, "TrayAI", $"Não foi possível registrar Ctrl+Alt+{id}. Outro programa pode usar esse atalho.", ToolTipIcon.Warning);
    }

    private async void HandleHotkey(int id)
    {
        switch (id)
        {
            case 0:
                screenshots.Clear();
                lastResult = "";
                tray.Text = "TrayAI — fila limpa";
                Notify("Fila resetada", "Capturas e resultado anterior foram apagados.");
                break;
            case 1:
                CaptureScreen();
                break;
            case 2:
                await ProcessQueue();
                break;
            case 3:
                ReturnResult();
                break;
            case 4:
                await CheckReady();
                break;
        }
    }

    private void CaptureScreen()
    {
        try
        {
            var bounds = Screen.PrimaryScreen?.Bounds ?? Screen.AllScreens[0].Bounds;
            using var bitmap = new Bitmap(bounds.Width, bounds.Height);
            using (var graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            screenshots.Add(ms.ToArray());
            tray.Text = $"TrayAI — {screenshots.Count} captura(s)";
            Notify("Captura adicionada", $"Fila: {screenshots.Count} imagem(ns). Ctrl+Alt+2 para processar.");
        }
        catch (Exception ex) { Notify("Erro na captura", ex.Message, ToolTipIcon.Error); }
    }

    private async Task ProcessQueue()
    {
        if (busy) { Notify("TrayAI ocupado", "Aguarde a solicitação atual terminar."); return; }
        if (screenshots.Count == 0) { Notify("Fila vazia", "Use Ctrl+Alt+1 para capturar a tela primeiro."); return; }

        var apiKey = LoadApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Notify("API não configurada", "Crie gemini.local.json na mesma pasta do TrayAI.exe com sua chave do Gemini.", ToolTipIcon.Error);
            return;
        }

        busy = true;
        tray.Text = "TrayAI — processando";
        try
        {
            var model = LoadModel();
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            var parts = new List<object>
            {
                new { text = "Analise as imagens de tela enviadas. Se houver uma questão de prova ou múltipla escolha, responda de forma direta no formato número/letra, por exemplo: (1/A), (2/C). Se houver várias questões, liste uma por linha. Se não for questão de alternativas, responda objetivamente em português do Brasil. Não invente informações quando algo estiver ilegível." }
            };
            foreach (var image in screenshots)
            {
                parts.Add(new { inline_data = new { mime_type = "image/png", data = Convert.ToBase64String(image) } });
            }
            var payload = JsonSerializer.Serialize(new { contents = new[] { new { parts } }, generationConfig = new { temperature = 0.2, maxOutputTokens = 2048 } });
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}");
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new Exception($"Gemini retornou HTTP {(int)response.StatusCode}: {ExtractApiError(body)}");
            using var doc = JsonDocument.Parse(body);
            lastResult = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
            if (string.IsNullOrWhiteSpace(lastResult)) throw new Exception("A API retornou uma resposta vazia.");
            screenshots.Clear();
            tray.Text = "TrayAI — resposta pronta";
            Clipboard.SetText(lastResult);
            Notify("Resposta pronta e copiada", Shorten(lastResult, 220));
        }
        catch (TaskCanceledException) { Notify("Tempo esgotado", "A chamada ao Gemini demorou demais. Tente novamente.", ToolTipIcon.Error); }
        catch (Exception ex) { Notify("Falha ao processar", ex.Message, ToolTipIcon.Error); }
        finally { busy = false; }
    }

    private async Task CheckReady()
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(LoadApiKey())) issues.Add("chave API ausente");
        if (screenshots.Count == 0) issues.Add("fila vazia");
        if (busy) issues.Add("requisição em andamento");
        if (issues.Count == 0)
        {
            tray.Text = "TrayAI — configuração local OK";
            Notify("Prontidão local OK", $"Modelo: {LoadModel()}. Chave encontrada e fila com {screenshots.Count} imagem(ns). A disponibilidade real do serviço só é confirmada ao processar.");
        }
        else
        {
            tray.Text = "TrayAI — verificar configuração";
            Notify("Verificação local", string.Join("; ", issues) + $". Modelo: {LoadModel()}.");
        }
        await Task.CompletedTask;
    }

    private void ReturnResult()
    {
        if (string.IsNullOrWhiteSpace(lastResult))
        {
            Notify("Nenhuma resposta", "Use Ctrl+Alt+2 para processar a fila antes de retornar o resultado.");
            return;
        }
        try
        {
            Clipboard.SetText(lastResult);
            Notify("Resultado copiado", Shorten(lastResult, 220));
        }
        catch (Exception ex) { Notify("Erro na área de transferência", ex.Message, ToolTipIcon.Error); }
    }

    private string LoadApiKey()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "gemini.local.json");
            if (!File.Exists(path)) return Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "";
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("api_key", out var key) ? key.GetString() ?? "" : "";
        }
        catch { return ""; }
    }

    private string LoadModel()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "gemini.local.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("model", out var model) && !string.IsNullOrWhiteSpace(model.GetString()))
                    return model.GetString()!;
            }
        }
        catch { }
        return "gemini-3.5-flash-lite";
    }

    private static string ExtractApiError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.GetProperty("error").GetProperty("message").GetString() ?? body;
        }
        catch { return body.Length > 500 ? body[..500] : body; }
    }

    private void ShowShortcuts() => Notify("Atalhos do TrayAI",
        "Ctrl+Alt+0: limpar fila e resposta\nCtrl+Alt+1: capturar tela\nCtrl+Alt+2: processar imagens\nCtrl+Alt+3: copiar último resultado\nCtrl+Alt+4: verificar prontidão");

    private void Notify(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        tray.ShowBalloonTip(3500, title, message, icon);
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    private static Icon CreateClockIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var face = new SolidBrush(Color.FromArgb(35, 95, 155));
        using var edge = new Pen(Color.White, 2);
        g.FillEllipse(face, 2, 2, 28, 28);
        g.DrawEllipse(edge, 2, 2, 28, 28);
        using var hands = new Pen(Color.White, 2.5f);
        g.DrawLine(hands, 16, 7, 16, 16);
        g.DrawLine(hands, 16, 16, 22, 19);
        return Icon.FromHandle(bmp.GetHicon());
    }

    protected override void ExitThreadCore()
    {
        for (int i = 0; i <= 4; i++) Native.UnregisterHotKey(hotkeyWindow.Handle, i);
        hotkeyWindow.Dispose();
        tray.Visible = false;
        tray.Dispose();
        base.ExitThreadCore();
    }

    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private readonly Action<int> callback;
        public HotkeyWindow(Action<int> callback)
        {
            this.callback = callback;
            CreateHandle(new CreateParams { Caption = "TrayAI_HotkeyWindow" });
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY) callback(m.WParam.ToInt32());
            base.WndProc(ref m);
        }
        public void Dispose() => DestroyHandle();
    }

    private static class Native
    {
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
