# Pengukur Size

Lihat ukuran folder langsung di samping File Explorer, tanpa membuka Properties satu per satu.

**[Unduh PengukurSize-Setup.exe](https://github.com/agentmainfrihandhika-cloud/pengukur-size/releases/latest/download/PengukurSize-Setup.exe)** (gratis, untuk Windows 10 dan 11 versi 64-bit)

![Panel Pengukur Size menampilkan ukuran isi sebuah folder](docs/panel.png)

## Yang bisa dilakukan

- Mengikuti folder yang sedang dibuka di File Explorer dan menampilkan ukuran semua isinya, dari yang terbesar.
- Menyorot folder yang kamu klik di Explorer.
- Menampilkan sisa ruang semua drive saat kamu membuka This PC.
- Berjalan di latar dengan ikon di dekat jam, dan bisa nyala otomatis bersama Windows.

## Cara memasang

1. Unduh installer dari tautan di atas, lalu klik dua kali.
2. Klik **Pasang**, lalu **Buka sekarang**.
3. Buka folder apa pun di File Explorer.

Tidak perlu hak administrator. Untuk menghapus, buka **Settings > Apps > Pengukur Size > Uninstall**.

> **Muncul "Windows protected your PC"?** Installer ini belum memakai tanda tangan digital berbayar, jadi Windows memberi peringatan. Klik **More info**, lalu **Run anyway**. Kalau ragu, kode sumbernya bisa kamu baca dan build sendiri.

## Tombol

| Aksi | Cara |
| --- | --- |
| Masuk ke folder | Klik dua kali di panel (Explorer ikut pindah) |
| Naik satu folder | `Backspace` |
| Hitung ulang | `F5` |
| Sembunyikan panel | Tombol X |
| Buka panel lagi | Klik ikon di dekat jam (mungkin di balik panah `^`) |
| Keluar sepenuhnya | Klik kanan ikon, pilih **Keluar** |

## Yang perlu diketahui

- Folder yang dikunci Windows tidak ikut dihitung. Jumlahnya tertulis di bagian bawah panel.
- Junction dan symlink ditandai "tautan" dan tidak dihitung, supaya isinya tidak terhitung dua kali.
- Perubahan jauh di dalam subfolder belum tentu langsung terlihat. Tekan `F5` untuk memastikan.
- Aplikasi ini hanya membaca ukuran file, dan tidak mengirim data apa pun ke internet.
- Sudah diuji di Windows 10. Dukungan tab Explorer di Windows 11 sudah ada, tetapi belum diuji di sana.

## Build sendiri

Tidak perlu Visual Studio. Compiler C# bawaan Windows sudah cukup:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Hasilnya `PengukurSize.exe` (aplikasi) dan `PengukurSize-Setup.exe` (installer).
