```csharp
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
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
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const int MAX_TOOLTIP_LENGTH = 63;

    private readonly NotifyIcon tray;
    private readonly HotkeyWindow hotkeyWindow;
    private readonly List<byte[]> screenshots = new();

    private string lastResult = "";
    private bool busy;
    private bool disposed;

    public TrayApplicationContext()
    {
        tray = new NotifyIcon
        {
            Icon = CreateClockIcon(),
            Text = "TrayAI",
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip()
        };

        tray.ContextMenuStrip.Items.Add(
            "Ver atalhos",
            null,
            (_, _) => ShowShortcuts()
        );

        tray.ContextMenuStrip.Items.Add(
            "Verificar prontidão",
            null,
            (_, _) => _ = CheckReady()
        );

        tray.ContextMenuStrip.Items.Add(
            "Abrir pasta de logs",
            null,
            (_, _) => OpenLogFolder()
        );

        tray.ContextMenuStrip.Items.Add(
            "Sair",
            null,
            (_, _) => ExitThread()
        );

        hotkeyWindow = new HotkeyWindow(HandleHotkey);

        Register(0, Keys.D0);
        Register(1, Keys.D1);
        Register(2, Keys.D2);
        Register(3, Keys.D3);
        Register(4, Keys.D4);

        Log("TrayAI iniciado.");
    }

    // =========================================================
    // ATALHOS
    // =========================================================

    private void Register(int id, Keys key)
    {
        bool registered = Native.RegisterHotKey(
            hotkeyWindow.Handle,
            id,
            MOD_CONTROL | MOD_ALT,
            (uint)key
        );

        if (!registered)
        {
            int error = Marshal.GetLastWin32Error();

            Log(
                $"Falha ao registrar Ctrl+Alt+{id}. " +
                $"Código do Windows: {error}."
            );
        }
        else
        {
            Log($"Atalho Ctrl+Alt+{id} registrado.");
        }
    }

    private async void HandleHotkey(int id)
    {
        try
        {
            Log($"Atalho recebido: Ctrl+Alt+{id}.");

            switch (id)
            {
                case 0:
                    ResetQueue();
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
        catch (Exception ex)
        {
            Log($"Erro inesperado no atalho {id}: {ex.Message}");
        }
    }

    // =========================================================
    // ATUALIZAR TEXTO DO ÍCONE
    // =========================================================

    private void UpdateTrayTooltip(string text)
    {
        if (disposed)
            return;

        string normalized = Regex.Replace(
            text ?? "",
            @"\s+",
            " "
        ).Trim();

        if (string.IsNullOrWhiteSpace(normalized))
            normalized = "TrayAI";

        // O Windows limita o texto do NotifyIcon a 63 caracteres.
        if (normalized.Length > MAX_TOOLTIP_LENGTH)
        {
            normalized = normalized.Substring(
                0,
                MAX_TOOLTIP_LENGTH
            ).TrimEnd();
        }

        try
        {
            tray.Text = normalized;
        }
        catch (Exception ex)
        {
            Log($"Não foi possível atualizar o texto do ícone: {ex.Message}");
        }
    }

    // =========================================================
    // FORMATAR RESPOSTAS PARA O ÍCONE
    // =========================================================

    private static string FormatTooltipAnswers(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return "Sem respostas";

        /*
         * Reconhece formatos como:
         * 1/A
         * 2/C
         * 10/B
         * (1/A)
         * 1 / A
         * 10 - C
         *
         * As alternativas aceitas são A, B, C, D e E.
         */

        MatchCollection matches = Regex.Matches(
            response,
            @"(?<!\d)(\d{1,2})\s*[/.-]\s*([A-E])\b",
            RegexOptions.IgnoreCase
        );

        if (matches.Count == 0)
            return "Sem respostas";

        StringBuilder output = new();

        foreach (Match match in matches)
        {
            string questionNumber = match.Groups[1].Value;
            string alternative = match.Groups[2].Value.ToUpperInvariant();

            string answer = $"{questionNumber}/{alternative}";

            // Evita repetir a mesma resposta consecutivamente.
            string current = output.ToString();

            if (current.Length > 0)
            {
                string[] existingAnswers = current.Split(' ');

                if (Array.Exists(
                    existingAnswers,
                    item => item == answer
                ))
                {
                    continue;
                }
            }

            int requiredLength = answer.Length;

            if (output.Length > 0)
                requiredLength++;

            // Não adiciona uma resposta que ultrapasse o limite do ícone.
            if (output.Length + requiredLength > MAX_TOOLTIP_LENGTH)
                break;

            if (output.Length > 0)
                output.Append(' ');

            output.Append(answer);
        }

        if (output.Length == 0)
            return "Sem respostas";

        return output.ToString();
    }

    // =========================================================
    // CTRL + ALT + 0: LIMPAR FILA
    // =========================================================

    private void ResetQueue()
    {
        screenshots.Clear();
        lastResult = "";

        UpdateTrayTooltip("TrayAI");

        Log("Fila de capturas e última resposta apagadas.");
    }

    // =========================================================
    // CTRL + ALT + 1: CAPTURAR TELA
    // =========================================================

    private void CaptureScreen()
    {
        try
        {
            Screen screen = Screen.PrimaryScreen
                ?? throw new InvalidOperationException(
                    "Não foi possível identificar a tela principal."
                );

            Rectangle bounds = screen.Bounds;

            using Bitmap bitmap = new(
                bounds.Width,
                bounds.Height
            );

            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(
                    bounds.Left,
                    bounds.Top,
                    0,
                    0,
                    bounds.Size
                );
            }

            using MemoryStream stream = new();

            bitmap.Save(stream, ImageFormat.Png);

            byte[] image = stream.ToArray();

            screenshots.Add(image);

            Log(
                $"Captura adicionada à fila. " +
                $"Total: {screenshots.Count}. " +
                $"Tamanho: {image.Length} bytes."
            );
        }
        catch (Exception ex)
        {
            Log($"Erro ao capturar a tela: {ex.Message}");
        }
    }

    // =========================================================
    // CTRL + ALT + 2: PROCESSAR FILA
    // =========================================================

    private async Task ProcessQueue()
    {
        if (busy)
        {
            Log(
                "Processamento ignorado: " +
                "já existe uma solicitação em andamento."
            );

            return;
        }

        if (screenshots.Count == 0)
        {
            Log("Processamento não iniciado: a fila está vazia.");
            return;
        }

        string apiKey = LoadApiKey();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Log(
                "Processamento não iniciado: chave da API ausente. " +
                "Verifique gemini.local.json."
            );

            return;
        }

        // Faz uma cópia das imagens que serão processadas.
        List<byte[]> imagesToProcess = new(screenshots);

        busy = true;

        Log(
            $"Iniciando processamento de " +
            $"{imagesToProcess.Count} imagem(ns)."
        );

        try
        {
            string model = LoadModel();

            Log($"Modelo configurado: {model}.");

            using HttpClient client = new()
            {
                Timeout = TimeSpan.FromSeconds(90)
            };

            List<object> parts = new()
            {
                new
                {
                    text =
                        "Analise cuidadosamente todas as imagens enviadas. " +

                        "Se houver questões de múltipla escolha, " +
                        "responda SOMENTE com o número da questão, " +
                        "uma barra e a letra da alternativa correta. " +

                        "Exemplos válidos: " +
                        "1/A, 2/C, 3/D, 10/B. " +

                        "Quando houver várias questões, coloque uma resposta " +
                        "por linha. " +

                        "Não escreva explicações, introduções, conclusões, " +
                        "parênteses, marcadores, títulos ou blocos Markdown. " +

                        "Não escreva nada além das respostas no formato " +
                        "NÚMERO/LETRA. " +

                        "Use somente as letras A, B, C, D ou E, conforme " +
                        "as alternativas disponíveis. " +

                        "Se não conseguir identificar uma resposta com " +
                        "segurança, não invente uma alternativa. " +

                        "Se a imagem não contiver questões, responda " +
                        "objetivamente em português do Brasil."
                }
            };

            foreach (byte[] image in imagesToProcess)
            {
                parts.Add(new
                {
                    inline_data = new
                    {
                        mime_type = "image/png",
                        data = Convert.ToBase64String(image)
                    }
                });
            }

            object payloadObject = new
            {
                contents = new[]
                {
                    new
                    {
                        parts
                    }
                },
                generationConfig = new
                {
                    temperature = 0.1,
                    maxOutputTokens = 2048
                }
            };

            string payload = JsonSerializer.Serialize(payloadObject);

            string endpoint =
                "https://generativelanguage.googleapis.com/v1beta/models/" +
                $"{Uri.EscapeDataString(model)}:generateContent";

            using HttpRequestMessage request = new(
                HttpMethod.Post,
                endpoint
            );

            request.Headers.Add("x-goog-api-key", apiKey);

            request.Content = new StringContent(
                payload,
                Encoding.UTF8,
                "application/json"
            );

            Log("Enviando imagens para a API do Gemini.");

            using HttpResponseMessage response =
                await client.SendAsync(request);

            string responseBody =
                await response.Content.ReadAsStringAsync();

            Log($"Resposta HTTP recebida: {(int)response.StatusCode}.");

            if (!response.IsSuccessStatusCode)
            {
                string apiError = ExtractApiError(responseBody);

                Log(
                    $"Erro da API do Gemini. " +
                    $"HTTP {(int)response.StatusCode}: {apiError}"
                );

                return;
            }

            using JsonDocument document =
                JsonDocument.Parse(responseBody);

            JsonElement root = document.RootElement;

            if (!root.TryGetProperty(
                    "candidates",
                    out JsonElement candidates)
                || candidates.ValueKind != JsonValueKind.Array
                || candidates.GetArrayLength() == 0)
            {
                Log(
                    "A API não retornou candidatos. " +
                    "Verifique a resposta e os possíveis bloqueios."
                );

                return;
            }

            JsonElement candidate = candidates[0];

            if (!candidate.TryGetProperty(
                    "content",
                    out JsonElement content)
                || !content.TryGetProperty(
                    "parts",
                    out JsonElement responseParts))
            {
                Log("A resposta da API não contém o conteúdo esperado.");
                return;
            }

            StringBuilder resultBuilder = new();

            foreach (JsonElement part in responseParts.EnumerateArray())
            {
                if (part.TryGetProperty(
                        "text",
                        out JsonElement textElement))
                {
                    string text = textElement.GetString() ?? "";

                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (resultBuilder.Length > 0)
                            resultBuilder.AppendLine();

                        resultBuilder.Append(text);
                    }
                }
            }

            string result = resultBuilder.ToString().Trim();

            if (string.IsNullOrWhiteSpace(result))
            {
                Log("A API respondeu, mas não retornou texto utilizável.");
                return;
            }

            // Guarda a resposta original completa para Ctrl+Alt+3.
            lastResult = result;

            // Extrai somente as respostas curtas para o ícone.
            string tooltipAnswers = FormatTooltipAnswers(result);

            UpdateTrayTooltip(tooltipAnswers);

            // Remove apenas as imagens que foram processadas.
            foreach (byte[] image in imagesToProcess)
            {
                screenshots.Remove(image);
            }

            Log(
                $"Processamento concluído. " +
                $"Caracteres recebidos: {result.Length}. " +
                $"Texto do ícone: {tooltipAnswers}. " +
                $"Capturas restantes na fila: {screenshots.Count}."
            );

            // Copia a resposta original completa, sem mostrar notificações.
            try
            {
                Clipboard.SetText(lastResult);

                Log("Resposta completa copiada para a área de transferência.");
            }
            catch (Exception ex)
            {
                Log(
                    "A resposta foi recebida, mas não pôde ser copiada " +
                    $"automaticamente: {ex.Message}"
                );
            }
        }
        catch (TaskCanceledException ex)
        {
            Log($"Tempo esgotado ao chamar o Gemini: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            Log($"Erro de conexão com o Gemini: {ex.Message}");
        }
        catch (JsonException ex)
        {
            Log($"Erro ao interpretar a resposta JSON: {ex.Message}");
        }
        catch (Exception ex)
        {
            Log($"Falha inesperada no processamento: {ex.Message}");
        }
        finally
        {
            busy = false;

            Log("Processamento encerrado.");
        }
    }

    // =========================================================
    // CTRL + ALT + 3: COPIAR ÚLTIMA RESPOSTA
    // =========================================================

    private void ReturnResult()
    {
        if (string.IsNullOrWhiteSpace(lastResult))
        {
            Log(
                "Tentativa de copiar resultado sem resposta disponível."
            );

            return;
        }

        try
        {
            Clipboard.SetText(lastResult);

            Log("Último resultado completo copiado novamente.");
        }
        catch (Exception ex)
        {
            Log($"Erro ao copiar o resultado: {ex.Message}");
        }
    }

    // =========================================================
    // CTRL + ALT + 4: VERIFICAR PRONTIDÃO
    // =========================================================

    private async Task CheckReady()
    {
        Log("Iniciando verificação de prontidão.");

        string apiKey = LoadApiKey();
        string model = LoadModel();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Log("Verificação: chave da API ausente.");
        }
        else
        {
            Log("Verificação: chave da API encontrada.");
        }

        Log($"Verificação: modelo configurado = {model}.");
        Log($"Verificação: imagens na fila = {screenshots.Count}.");
        Log($"Verificação: processamento ocupado = {busy}.");

        string path = Path.Combine(
            AppContext.BaseDirectory,
            "gemini.local.json"
        );

        Log(
            $"Verificação: arquivo de configuração existe = " +
            $"{File.Exists(path)}."
        );

        await Task.CompletedTask;
    }

    // =========================================================
    // CONFIGURAÇÃO
    // =========================================================

    private string LoadApiKey()
    {
        try
        {
            string path = Path.Combine(
                AppContext.BaseDirectory,
                "gemini.local.json"
            );

            if (!File.Exists(path))
            {
                Log("Arquivo gemini.local.json não encontrado.");

                return Environment.GetEnvironmentVariable("GEMINI_API_KEY")
                    ?? "";
            }

            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllText(path)
            );

            if (!document.RootElement.TryGetProperty(
                    "api_key",
                    out JsonElement keyElement))
            {
                Log("O arquivo de configuração não contém api_key.");

                return "";
            }

            string key = keyElement.GetString() ?? "";

            if (key.Contains(
                "COLE_SUA_CHAVE_AQUI",
                StringComparison.OrdinalIgnoreCase))
            {
                Log(
                    "A chave configurada ainda parece ser " +
                    "um texto de exemplo."
                );

                return "";
            }

            return key;
        }
        catch (Exception ex)
        {
            Log($"Erro ao ler a chave da API: {ex.Message}");

            return "";
        }
    }

    private string LoadModel()
    {
        try
        {
            string path = Path.Combine(
                AppContext.BaseDirectory,
                "gemini.local.json"
            );

            if (File.Exists(path))
            {
                using JsonDocument document = JsonDocument.Parse(
                    File.ReadAllText(path)
                );

                if (document.RootElement.TryGetProperty(
                        "model",
                        out JsonElement modelElement))
                {
                    string? model = modelElement.GetString();

                    if (!string.IsNullOrWhiteSpace(model))
                        return model;
                }
            }
        }
        catch (Exception ex)
        {
            Log($"Erro ao ler o modelo configurado: {ex.Message}");
        }

        return "gemini-2.5-flash";
    }

    // =========================================================
    // TRATAMENTO DE ERROS DA API
    // =========================================================

    private static string ExtractApiError(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);

            if (document.RootElement.TryGetProperty(
                    "error",
                    out JsonElement error))
            {
                if (error.TryGetProperty(
                        "message",
                        out JsonElement message))
                {
                    return message.GetString()
                        ?? "Erro sem mensagem.";
                }
            }

            return "A API retornou um erro sem detalhes.";
        }
        catch
        {
            return "Não foi possível interpretar a resposta de erro.";
        }
    }

    // =========================================================
    // LOG
    // =========================================================

    private static void Log(string message)
    {
        try
        {
            string path = Path.Combine(
                AppContext.BaseDirectory,
                "trayai.log"
            );

            string line =
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}" +
                Environment.NewLine;

            File.AppendAllText(path, line, Encoding.UTF8);
        }
        catch
        {
            // O programa continua funcionando se não conseguir gravar o log.
        }
    }

    // =========================================================
    // ABRIR PASTA DE LOGS
    // =========================================================

    private void OpenLogFolder()
    {
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo
                {
                    FileName = AppContext.BaseDirectory,
                    UseShellExecute = true
                }
            );
        }
        catch (Exception ex)
        {
            Log(
                $"Não foi possível abrir a pasta do programa: {ex.Message}"
            );
        }
    }

    // =========================================================
    // MOSTRAR ATALHOS
    // =========================================================

    private void ShowShortcuts()
    {
        MessageBox.Show(
            "Ctrl + Alt + 0 — Limpar fila\n" +
            "Ctrl + Alt + 1 — Capturar tela\n" +
            "Ctrl + Alt + 2 — Processar imagens\n" +
            "Ctrl + Alt + 3 — Copiar última resposta\n" +
            "Ctrl + Alt + 4 — Verificar prontidão",
            "TrayAI — Atalhos",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information
        );
    }

    // =========================================================
    // ÍCONE DE RELÓGIO CINZA
    // =========================================================

    private static Icon CreateClockIcon()
    {
        using Bitmap bitmap = new(32, 32);

        using Graphics graphics = Graphics.FromImage(bitmap);

        graphics.SmoothingMode =
            System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        graphics.Clear(Color.Transparent);

        using SolidBrush face = new(
            Color.FromArgb(100, 100, 100)
        );

        using Pen border = new(Color.White, 2);

        graphics.FillEllipse(face, 2, 2, 28, 28);

        graphics.DrawEllipse(border, 2, 2, 28, 28);

        using Pen hands = new(Color.White, 2.5f);

        graphics.DrawLine(hands, 16, 7, 16, 16);

        graphics.DrawLine(hands, 16, 16, 22, 19);

        return Icon.FromHandle(bitmap.GetHicon());
    }

    // =========================================================
    // ENCERRAMENTO
    // =========================================================

    protected override void ExitThreadCore()
    {
        if (!disposed)
        {
            disposed = true;

            for (int i = 0; i <= 4; i++)
            {
                Native.UnregisterHotKey(
                    hotkeyWindow.Handle,
                    i
                );
            }

            hotkeyWindow.Dispose();

            tray.Visible = false;

            Icon? icon = tray.Icon;

            tray.Dispose();

            icon?.Dispose();

            Log("TrayAI encerrado.");
        }

        base.ExitThreadCore();
    }

    // =========================================================
    // JANELA INVISÍVEL PARA RECEBER ATALHOS
    // =========================================================

    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private readonly Action<int> callback;

        public HotkeyWindow(Action<int> callback)
        {
            this.callback = callback;

            CreateHandle(
                new CreateParams
                {
                    Caption = "TrayAI_HotkeyWindow"
                }
            );
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WM_HOTKEY)
            {
                callback(message.WParam.ToInt32());
            }

            base.WndProc(ref message);
        }

        public void Dispose()
        {
            DestroyHandle();
        }
    }

    // =========================================================
    // FUNÇÕES NATIVAS DO WINDOWS
    // =========================================================

    private static class Native
    {
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(
            IntPtr hWnd,
            int id,
            uint fsModifiers,
            uint vk
        );

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UnregisterHotKey(
            IntPtr hWnd,
            int id
        );
    }
}
```
