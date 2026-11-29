# Ciranda

Conversor e caixa de ferramentas de arquivos **sem cliques** para Windows 10 (22H2) e 11: comece a arrastar um
arquivo, **toque** uma tecla e solte sobre uma fatia da roda que aparece no cursor. O resultado é salvo ao lado do
original, que nunca é alterado. Tudo roda offline, no seu computador.

| Converter (Shift) | Ferramentas (Ctrl) | Ações (Alt) |
|---|---|---|
| ![Roda Converter, estilo neumórfico claro](docs/images/roda-neumorphic-light-convert-jpg.png) | ![Roda Ferramentas de vídeo, estilo vidro fosco escuro](docs/images/roda-glass-dark-tools-video.png) | ![Roda Ações, estilo vidro líquido claro](docs/images/roda-liquid-light-actions.png) |

Imagens geradas pelo próprio app (`Ciranda.exe --render-preview <pasta>`), sem captura de tela. Na roda
Converter cada formato tem a sua cor (DOCX azul, XLSX verde, PPTX laranja, PDF vermelho…).

## Como usar

1. Comece a arrastar um arquivo (do Explorer, da área de trabalho, de um anexo de e-mail…).
2. Sem soltar o botão, **toque** (aperte e solte) uma tecla:
   - **Shift** — converter: os formatos possíveis para aquele arquivo;
   - **Ctrl** — ferramentas: comprimir, aparar, recortar, editar, organizar…;
   - **Alt** — ações: compartilhar, flutuar (prateleira), copiar, mover, copiar caminho, terminal.
3. Leve o cursor na direção da fatia e solte. Soltar no centro, ou apertar **Esc**, cancela.

Tocar outra tecla com a roda aberta troca de roda. Com vários arquivos, a roda mostra só o que vale para todos
(e as ferramentas de vários arquivos: criar PDF, colagem, juntar vídeos, mesclar PDFs).

**Sem arrastar:** selecione arquivos no Explorer e use o atalho global (padrão **Ctrl+Alt+Espaço**, configurável),
o item **“Abrir na Ciranda”** do menu de contexto (no Windows 11, em “Mostrar mais opções”) ou **Abrir arquivo…**
na bandeja. Nesse modo a roda aceita setas, Enter, 1–9, Tab e Esc.

Fatias que dependem de algo ausente (por exemplo, PowerPoint ou LibreOffice para apresentações) aparecem
desabilitadas com o motivo; em Configurações → Mecanismos há o botão **Como instalar**.

![Fatias desabilitadas mostram o motivo](docs/images/roda-neumorphic-dark-convert-pptx-disabled.png)

## O que a Ciranda faz

| Categoria (entradas) | Converte para | Ferramentas |
|---|---|---|
| Imagens (JPG, PNG, WebP, HEIC, TIFF, AVIF, BMP, SVG) | JPG, PNG, WebP, HEIC, TIFF, AVIF, BMP, PDF | comprimir, metadados (incl. GPS), editar, anotar, fundo, recortar, ocultar rostos/texto; com vários arquivos: criar PDF, colagem |
| Vídeo (MP4, MOV, MKV, WebM, AVI, WMV) | MP4, MOV, MKV, WebM, AVI, WMV, GIF, MP3 | comprimir (inclusive até um tamanho), metadados, mudo, aparar, recortar, velocidade, quadro, dividir, ocultar; juntar vídeos |
| Áudio (MP3, M4A, WAV, FLAC, OGG, OPUS, AIFF, WMA) | os mesmos formatos | comprimir, metadados, normalizar (LUFS), visualizar, aparar, canais, bipe |
| PDF | DOCX, ODT, PPTX, XLSX, JPG, PNG, EPUB, TXT, MD | comprimir, metadados, dividir, organizar; mesclar PDFs |
| Documentos (DOCX, DOC, ODT, Pages, MD, TXT, RTF, RTFD, HTML) | DOCX, ODT, PDF, TXT, MD, HTML, EPUB, PNG, JPG | — |
| Apresentações (PPTX, PPT, ODP) | PDF, JPG, PNG | — |
| Planilhas (XLSX, XLS, ODS, CSV, TSV) | XLSX, ODS, CSV, TSV, PDF | — |
| EPUB | PDF, DOCX, ODT, TXT, MD, HTML | — |
| Legendas (SRT, VTT) | SRT, VTT, TXT | — |
| Compactados (ZIP, TAR, GZIP, RAR, 7Z) | ZIP, TAR, GZIP | extrair (com proteção contra zip-slip e zip bomb) |

A lista completa e sempre atualizada fica em Configurações → Formatos (gerada do mesmo catálogo que monta as
rodas e os testes).

Regras de saída: `foto.jpg` → `foto.png`; em conflito, `foto (2).png`; ferramentas usam sufixo, como
`foto (comprimida).jpg`. A pasta de saída pode ser ao lado do original (padrão), uma pasta fixa ou “perguntar
sempre”. A escrita é atômica: um arquivo temporário só vira o resultado quando termina.

## Instalação

Baixe `Ciranda-Setup-<versão>-x64.exe` e execute. A instalação é por usuário (não pede administrador), vai para
`%LOCALAPPDATA%\Programs\Ciranda`, cria o atalho no Menu Iniciar e oferece “Iniciar com o Windows” e
“Abrir na Ciranda”. FFmpeg, Pandoc e qpdf vêm junto. Para documentos do Office, a Ciranda usa o Microsoft Office
instalado e, na falta dele, o LibreOffice; sem nenhum dos dois, há caminhos alternativos (Pandoc/WebView2) para a
maioria das conversões.

A desinstalação remove tudo o que a Ciranda registrou no Windows e pergunta se deve apagar também as
configurações (`%APPDATA%\Ciranda`) e os registros (`%LOCALAPPDATA%\Ciranda`).

> O instalador não é assinado digitalmente: o SmartScreen pode mostrar “O Windows protegeu o computador”.
> Clique em **Mais informações → Executar assim mesmo**.

## Configurações

Geral (iniciar com o Windows, idioma pt-BR/en, tema, notificações), Atalhos (teclas das rodas, duração do toque,
atalho global), Aparência (estilo **Neumórfico**, **Vidro fosco** ou **Vidro líquido** — transparente, mostra o
que está atrás e curva a imagem nas bordas —, tamanho, animações, cor de destaque, cores por formato), Saída,
Qualidade (JPG/WebP/AVIF/HEIC, CRF do vídeo, taxa do áudio, tarefas simultâneas), Mecanismos, Formatos e
Sobre/licenças. Ficam em `%APPDATA%\Ciranda\settings.json`, com versão de esquema e migração.

## Para desenvolvedores

Requisitos: Windows 10 22H2+ x64, .NET SDK 10.0.101 (ver `global.json`), PowerShell 5.1+.

```powershell
powershell -ExecutionPolicy Bypass -File engines\fetch.ps1   # FFmpeg, Pandoc e qpdf (versões fixas, SHA-256)
dotnet build Ciranda.sln -warnaserror
dotnet test Ciranda.sln                                        # ~560 testes: catálogo, matriz de conversão, ferramentas, janelas
powershell -ExecutionPolicy Bypass -File build\package.ps1    # publica e gera os instaladores em artifacts\installer
```

- `tools\DragHarness` simula arrastos, toques de tecla e o atalho global de verdade (mexe no mouse e no teclado)
  e confere o resultado pelo canal de automação (`Ciranda.exe --automation`).
- `Ciranda.exe --render-preview <pasta> [--lang pt-BR|en]` gera as imagens da roda em todos os estilos.
- `Ciranda.exe --perf-test` mede o tempo de quadro da roda (resultados em `docs/perf.md`).
- Decisões de projeto: `docs/decisions.md`. Checklist de testes manuais: `docs/QA-manual.md`.

Estrutura: `src/Ciranda.Core` (catálogo, modelos, fila, nomes de saída, configurações), `src/Ciranda.Interop`
(ganchos globais, soltura OLE, telas), `src/Ciranda.Engines` (conversores e ferramentas), `src/Ciranda.App`
(WPF: bandeja, roda, HUD, janelas, Configurações), `tests/`, `tools/`, `installer/`, `build/`.

## Limitações conhecidas

- No Windows 11, “Abrir na Ciranda” fica em “Mostrar mais opções” (o menu compacto só lista extensões de apps
  empacotados em MSIX).
- O build arm64 é gerado, mas não foi testado em hardware ARM; os mecanismos externos são x64 e rodam pela
  emulação do Windows 11 (no Windows 10 ARM não rodam).
- As rotas via LibreOffice estão implementadas, mas não são exercitadas pelos testes automáticos (a máquina de
  desenvolvimento tem Microsoft Office, não LibreOffice).
- OCR usa o reconhecimento de texto do Windows (Tesseract não é incluído).

## Licenças

O código da Ciranda é distribuído com os componentes de terceiros listados em
[docs/THIRD-PARTY-NOTICES.md](docs/THIRD-PARTY-NOTICES.md) (FFmpeg sob GPL — build “full” —, Pandoc sob GPL,
qpdf sob Apache-2.0, Magick.NET, PDFium, PdfPig, PDFsharp, WPF-UI e outros sob licenças permissivas).
