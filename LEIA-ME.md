# TrayAI — versão portátil para Windows

Aplicativo de bandeja, sem janela principal, com ícone de relógio e atalhos globais. Projeto novo, independente do TrayAssist original.

## Atalhos
- `Ctrl + Alt + 0`: limpa a fila de imagens e o último resultado.
- `Ctrl + Alt + 1`: captura a tela principal e adiciona a imagem à fila.
- `Ctrl + Alt + 2`: envia as capturas da fila ao Gemini; ao concluir, copia a resposta para a área de transferência.
- `Ctrl + Alt + 3`: copia novamente o último resultado.
- `Ctrl + Alt + 4`: verifica a configuração local e mostra o estado em uma notificação.

O aplicativo não abre uma janela principal. Para encerrar, clique com o botão direito no ícone perto do relógio e escolha **Sair**.

## Configuração da API
1. Renomeie `gemini.local.example.json` para `gemini.local.json`.
2. Preencha `api_key` com sua chave do Google AI Studio.
3. O modelo padrão é `gemini-3.5-flash-lite`; pode ser alterado no campo `model`.
4. Mantenha `gemini.local.json` na mesma pasta que `TrayAI.exe`.

**Segurança:** a chave no JSON fica em texto simples. Não compartilhe o arquivo nem o pendrive com outras pessoas. A captura da tela é enviada ao Google Gemini quando você usa Ctrl+Alt+2.

## Como obter o EXE
O projeto usa .NET 8 e pode gerar um executável único para Windows x64, sem precisar instalar .NET no computador de destino.

### Opção recomendada: GitHub Actions
1. Crie um repositório privado no GitHub.
2. Envie os arquivos deste projeto para esse repositório, mantendo `.github/workflows/build-windows.yml`.
3. Abra a aba **Actions**, escolha **Build TrayAI for Windows** e execute **Run workflow** (ou faça um push para `main`/`master`).
4. Ao terminar, abra a execução e baixe o artefato `TrayAI-win-x64`.
5. Extraia `TrayAI.exe` para a pasta do pendrive e coloque `gemini.local.json` na mesma pasta.

Não envie `gemini.local.json` para o GitHub.

## Limitações importantes
- Esta versão foi preparada como código-fonte e pipeline de compilação; o executável ainda precisa ser compilado pelo fluxo do Windows.
- O atalho Ctrl+Alt+3 copia o resultado para a área de transferência e exibe uma notificação, pois o app não abre uma janela.
- Ctrl+Alt+4 verifica a configuração local; a disponibilidade real da API só pode ser confirmada ao processar uma captura.
- Atalhos podem falhar se outro aplicativo já estiver usando a mesma combinação.
- O Windows ou políticas corporativas podem bloquear executáveis desconhecidos.
