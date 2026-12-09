# Open Chatter untuk Linux dan macOS

Ini edisi lintas platform awal. Aplikasinya berjalan sebagai proses lokal, membuka UI di browser, dan mengirim chat ke server llama.cpp yang menyediakan API OpenAI-compatible. Proyek WinForms Windows tetap terpisah.

## Yang dibutuhkan

- .NET 10 SDK untuk build, atau gunakan paket mandiri dari workflow rilis.
- `llama-server` llama.cpp yang sudah berjalan. Contoh:

  ```sh
  ./llama-server -m /path/ke/model.gguf --host 127.0.0.1 --port 8080
  ```

## Build paket mandiri

Di Ubuntu atau Debian:

```sh
chmod +x publish-linux.sh
./publish-linux.sh
```

Script membuat paket `linux-x64` dan `linux-arm64` di folder `publish/` repositori. Setelah menyalin paket, jalankan `chmod +x OpenChatter` bila perlu, lalu `./OpenChatter`. Di macOS:

```sh
chmod +x publish-macos.sh
./publish-macos.sh
```

Script membuat paket Intel (`osx-x64`) dan Apple Silicon (`osx-arm64`). Jalankan binary `OpenChatter` dari paket yang sesuai. Browser akan terbuka otomatis; bila tidak, alamat lokal akan tercetak di terminal. Tekan Ctrl+C di terminal untuk menutup aplikasi. Paket belum ditandatangani/notarisasi Apple.

Pada penggunaan pertama, buka **Pengaturan**, masukkan alamat llama-server, lalu pilih **Muat model**. Daftar model dari endpoint `/v1/models` akan muncul; pilih model yang diinginkan dan tekan **Simpan**.

Workflow GitHub Actions `.github/workflows/cross-platform.yml` membuat paket mandiri untuk empat arsitektur. Jalankan workflow secara manual atau unduh artefak dari hasil build branch/PR.

## Cakupan edisi awal

Edisi ini menyediakan chat streaming, menyimpan satu percakapan di penyimpanan browser, dan mengatur endpoint/model. Pengelola unduhan model, pencarian Hugging Face, daftar beberapa percakapan, lampiran gambar, serta fitur suara dari edisi Windows belum dipindahkan. Paket target disiapkan oleh workflow berjalan di runner Linux/macOS; menjalankannya pada perangkat target tetap perlu dicek.
