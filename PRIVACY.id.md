# Kebijakan privasi

English: [PRIVACY.md](PRIVACY.md)

TsundereRoute tidak mengumpulkan data tentang Anda. Aplikasi ini tidak memiliki telemetri, analitik, pelaporan kerusakan, dan akun. Pengembang tidak menerima apa pun dari PC Anda.

## Yang disimpan di PC Anda

- **Pengaturan dan kondisi aplikasi**, per pengguna Windows, di `%LOCALAPPDATA%\TsundereRoute`: berkas pengaturan, kondisi UI (preferensi jendela, widget, dan pembaruan), dan berkas runtime untuk backend pengembangan.
- **Log layanan dan log ping**, di `%ProgramData%\TsundereRoute\logs`, serta berkas runtime yang ditulis layanan di `%ProgramData%\TsundereRoute`. Log ping berupa berkas CSV harian. Log dapat berisi alamat IP, nama jaringan Wi-Fi, dan target ping.
- **Unduhan pembaruan**, di `%TEMP%\TsundereRoute-update`, hanya saat Anda memasang pembaruan.

Semua data tetap di PC Anda kecuali Anda sendiri yang membagikannya.

## Koneksi yang dibuat aplikasi

- **Ping dan probe ke target Anda.** TsundereRoute melakukan ping ke target yang Anda atur, misalnya gateway atau situs web yang ingin Anda pantau. Setiap target dapat melihat alamat IP publik Anda dan bahwa Anda mengirim lalu lintas ke sana.
- **Pemeriksaan pembaruan.** Sekitar sekali sehari, aplikasi meminta rilis terbaru dari API GitHub (`api.github.com`). GitHub melihat alamat IP Anda, seperti pada setiap permintaan web. Anda dapat mematikannya di Pengaturan dengan **Periksa pembaruan secara otomatis**, dan tetap dapat memeriksa secara manual di halaman Tentang.
- **Unduhan pembaruan.** Hanya saat Anda mengklik **Perbarui sekarang**, aplikasi mengunduh pemasang dan berkas checksum-nya dari GitHub Releases, lalu memeriksa checksum sebelum menjalankan pemasang.

API lokal yang dipakai aplikasi untuk berkomunikasi dengan layanan hanya mendengarkan di `127.0.0.1` (PC ini). API tersebut tidak dapat dijangkau dari jaringan.

## Ekspor diagnostik

**Ekspor diagnostik** di halaman Tentang menyimpan berkas zip ke lokasi yang Anda pilih. Isinya berupa versi, pengaturan, dan log 7 hari terakhir, dengan nama jaringan Wi-Fi, alamat IP dan MAC, nama pengguna dan komputer, serta token API diganti placeholder. Tidak ada yang dikirim ke mana pun. Periksa berkas itu sebelum dibagikan, karena nama host yang Anda ketik sebagai target ping tidak disamarkan.

## Menghapus data Anda

Mencopot TsundereRoute menghapus aplikasi, layanan, dan entri mulai saat masuk, tetapi pengaturan dan log Anda tetap disimpan. Untuk menghapus semuanya, hapus juga folder berikut:

- `%LOCALAPPDATA%\TsundereRoute`
- `%ProgramData%\TsundereRoute`
- `%TEMP%\TsundereRoute-update`, jika ada

## Kontak

Pertanyaan dan laporan bug: [GitHub issues](https://github.com/DarkTama/TsundereRoute/issues). Untuk masalah keamanan, gunakan [security advisory privat](https://github.com/DarkTama/TsundereRoute/security/advisories/new) dan baca [SECURITY.md](SECURITY.md). Jangan masukkan data pribadi ke issue publik.

## Perubahan kebijakan ini

Perubahan dijelaskan di [CHANGELOG.md](CHANGELOG.md) dan berlaku mulai rilis yang memuatnya.
