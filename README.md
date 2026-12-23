# Open Chatter 2.0

A local AI chat app for Windows. It runs language models on your own computer with [llama.cpp](https://github.com/ggml-org/llama.cpp), so there is no account, no API key, and your chats stay on your machine.

**Website and download:** https://andi-arsal.github.io/OpenChatter2.0/

## Features

- **Local models.** Download GGUF models from Hugging Face inside the app (a recommended list is built in), or point it at your own models folder. GPU acceleration through Vulkan, or CPU only.
- **Model profiles.** Customize each model without touching its file. Click **Customize** next to a model in the Model Manager (tab *Local models*):
  - a system prompt (persona) added to the built-in one,
  - answer style: temperature, top P, top K, repeat penalty and maximum answer length,
  - engine overrides per model: context size, CPU threads, GPU or CPU,
  - an optional [LoRA](https://github.com/ggml-org/llama.cpp/tree/master/tools/export-lora) adapter (`.gguf`) with an adjustable strength.

  Style and persona changes apply immediately. Changing context, threads, GPU or LoRA reloads the model. **Restore defaults** removes the profile. Profiles are stored in `settings.json`, keyed by model file. The LoRA adapter must be made for the same base model.
- **Image understanding.** Attach a picture and ask about it, with any model that supports vision.
- **Web search without an API key.** Automatic, always, or off. It answers with numbered sources, and shows pictures from the source pages. Search uses [Parallel](https://parallel.ai) with Wikipedia as a fallback.
- **Agent mode.** Tick **Agent** under the message box and give a task. The model works step by step with these tools:
  - `web_search` and `fetch_url` to research the web,
  - `list_files`, `read_file` and `write_file` inside its own workspace folder.

  Right-click the Agent toggle to open the workspace folder (`%LocalAppData%\OpenChatter2.0\agent-workspace`).
- **Offline voice output** (Supertonic 3) and **voice input** (OpenAI Whisper), both running on your computer.
- **17 interface languages.** The Model profiles screen is translated into Indonesian and English so far; the other languages show Indonesian text there.
- Chat history, rename and delete, Markdown rendering with code highlighting. The AI writes a short title for each new chat after its first answer; a title you rename yourself is never overwritten.

## Install

1. Download `OpenChatter-Setup.exe` from the [latest release](https://github.com/andi-arsal/OpenChatter2.0/releases/latest) or from the website.
2. Run it. The installer is not code-signed yet, so Windows SmartScreen may warn you. Compare the SHA-256 checksum shown on the website with the file you downloaded.
3. On first start, let the app download the llama.cpp engine and a model.

**Requirements:** 64-bit Windows 10 or 11, .NET Framework 4.7.2 or later, and the Microsoft Edge WebView2 Runtime (already present on most Windows 11 systems). RAM and disk space depend on the model; 16 GB of RAM is comfortable for the recommended models.

## Agent mode: what it can and cannot do

Agent mode is deliberately limited.

- Files can only be read and written inside the workspace folder. Paths that leave it are rejected.
- There is no tool to delete files or run commands.
- Web access refuses localhost and private network addresses, including through redirects.
- Web pages and file contents are treated as untrusted data. A page can still try to influence the model, so keep sensitive files out of the workspace.
- A tool-call loop runs for at most 8 steps. Quality depends on the model: a small model handles two or three steps well, while longer tasks need a larger one.

The agent uses a plain-text tool format (`<tool>{"name": ..., "args": ...}</tool>`), so it does not depend on a model's native tool calling.

## Privacy

- The model, chats, and voice processing all run locally. Microphone recordings are not saved.
- When web search is used, the search query is sent to Parallel, or to Wikipedia as a fallback. For follow-up questions the query may include parts of the conversation. Choose **Web: Off** to disable search.
- Pictures shown with answers are downloaded by the app from the result pages, so those sites can see your IP address. The pictures are stored in `%LocalAppData%\OpenChatter2.0\images` and removed after 60 days. The page itself never loads images directly from other sites.
- Agent mode can open any web page the model asks for.
- Downloading the engine and models connects to GitHub and Hugging Face.

## Build from source

You need Visual Studio 2019 or later (or Build Tools) with the .NET Framework 4.7.2 targeting pack.

```powershell
msbuild OpenChatter2.0.csproj /p:Configuration=Release
```

The app is a WinForms shell hosting a WebView2 page. The main parts:

| Path | Purpose |
|---|---|
| `Core/` | Chat flow (`ChatService`), llama.cpp engine control, web search, agent tools, image finder, speech |
| `Host/AppController.cs` | Bridge between the web UI and the core |
| `Web/` | The user interface (HTML, CSS, JavaScript), embedded in the executable |
| `Lang/` | Interface translations, one file per language |
| `Installer/` | Installer project and build scripts |
| `Website/` | The download website |
| `CrossPlatform/` | Early Linux and macOS edition, see its own README |

### Build the installer

```powershell
powershell -ExecutionPolicy Bypass -File Installer\build-installer.ps1
powershell -ExecutionPolicy Bypass -File Installer\update-website.ps1
```

The first script builds the app and creates `Installer\Output\OpenChatter-Setup.exe`. It needs `LLArchiver.exe` (set `LLARCHIVER_EXE` or pass `-LLArchiver`). The second copies the installer into `Website\` and updates its size and checksum. Set one of the `SIGN_*` environment variables described in `build-installer.ps1` to sign the build.

### Publish the website

```powershell
powershell -ExecutionPolicy Bypass -File Installer\publish-pages.ps1 -Push
```

This assembles `Website\` for GitHub Pages and pushes it to the `gh-pages` branch. Download buttons point to the latest GitHub Release, so upload `OpenChatter-Setup.exe` and `OpenChatter-Setup.zip` there.

## License

MIT. See [LICENSE.txt](LICENSE.txt). Third-party components are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). The voice model has its own license, shown in the installer and on the website.

## WhatsApp API

Menu **Pengaturan > WhatsApp API** menautkan nomor WhatsApp lewat QR, mengirim pesan, dan (opsional) membalas chat pribadi
yang masuk dengan model lokal. Bridge-nya ada di `whatsapp-mcp/` (dari [lharries/whatsapp-mcp](https://github.com/lharries/whatsapp-mcp),
berbasis [whatsmeow](https://github.com/tulir/whatsmeow)), dengan tambahan status/QR/putus sesi, token pengaman, dan antrean pesan masuk.

### Build bridge (sekali)

Butuh Go dan compiler C (mis. WinLibs):

```powershell
cd whatsapp-mcp\whatsapp-bridge
$env:CGO_ENABLED = "1"
go build -ldflags="-s -w" -o whatsapp-bridge.exe .
```

Aplikasi mencari `whatsapp\whatsapp-bridge.exe` di samping exe, lalu `whatsapp-mcp\whatsapp-bridge\` saat pengembangan.
`Installer\pack-payload.ps1` menyertakannya bila sudah dibuild.

### Pemakaian

1. Tab **Pengaturan**: aktifkan, cek port (bawaan 8091) dan kode negara.
2. Tab **Koneksi**: **Mulai bridge**, lalu scan QR (WhatsApp > Perangkat tertaut). Sesi tersimpan di `%LOCALAPPDATA%\OpenChatter2.0\whatsapp`.
3. Tab **Asisten** (mati secara bawaan): instruksi umum, model, dan **aturan balasan**. Aturan pertama yang kata kuncinya cocok dipakai;
   bila tidak ada, model memilih berdasarkan "Kapan dipakai". Tiap aturan bisa memakai model sendiri.

Asisten hanya membalas chat pribadi berisi teks selama aplikasi terbuka, diam sementara setelah Anda membalas sendiri, dan dibatasi
per nomor per jam serta 200 balasan per hari. Ia tidak punya akses ke alat Agent, file, web, ataupun chat aplikasi.

### Server MCP (opsional)

`whatsapp-mcp/whatsapp-mcp-server` memberi klien MCP (mis. Claude Desktop) akses baca dan kirim WhatsApp; otomatis memakai
data dan token bridge milik Open Chatter. Jalankan `uv sync` di folder itu, lalu daftarkan seperti di `whatsapp-mcp/README.md`.
Klien tersebut dapat membaca seluruh riwayat pesan yang tersimpan, jadi daftarkan hanya bila memang diperlukan.

> **Perhatian:** ini jalur tidak resmi; WhatsApp dapat memblokir nomor yang memakainya. Pesan yang masuk dan keluar juga tersimpan
> di komputer ini (`whatsapp\store\messages.db`) sampai sesi diputus.
