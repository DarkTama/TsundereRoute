package i18n

import (
	"math/rand"
	"sync"
)

// Category names a group of tsundere lines.
type Category string

// Quote categories.
const (
	QuoteFailover       Category = "failover"
	QuoteRecovery       Category = "recovery"
	QuoteForcePrimary   Category = "force_primary"
	QuoteForceSecondary Category = "force_secondary"
	QuoteAutoMode       Category = "auto_mode"
	QuoteBothDown       Category = "both_down"
	QuoteHealthy        Category = "healthy"
	QuoteDegraded       Category = "degraded"
)

var (
	quoteMu   sync.Mutex
	lastQuote = map[Category]int{}
)

// NextQuote picks a random line of the category, never the one picked last
// time. The index is valid for every language.
func NextQuote(c Category) int {
	n := len(quotesEN[c])
	if n < 2 {
		return 0
	}
	quoteMu.Lock()
	defer quoteMu.Unlock()
	last, picked := lastQuote[c]
	var i int
	if picked {
		if i = rand.Intn(n - 1); i >= last {
			i++
		}
	} else {
		i = rand.Intn(n)
	}
	lastQuote[c] = i
	return i
}

// Quote returns line i of the category in lang, or "" if there is none.
func Quote(lang string, c Category, i int) string {
	table := quotesEN
	if lang == "id" {
		table = quotesID
	}
	if i < 0 || i >= len(table[c]) {
		return ""
	}
	return table[c][i]
}

var quotesEN = map[Category][]string{
	QuoteFailover: {
		"I-it's not like I wanted to use Wi-Fi, Ethernet just dropped! Don't get the wrong idea, b-baka!",
		"Ethernet is ghosting me... f-fine, I guess your silly hotspot will have to do! But only because I have no choice!",
		"Hmph! Secondary connection engaged. It's not because I like your Wi-Fi, it's just keeping your packets alive!",
		"Cable disconnected?! S-seriously?! Don't blame me if your ping goes up on Wi-Fi!",
		"Fine! I'll route over wireless for now! But Ethernet better come back soon or I'll be really mad!",
	},
	QuoteRecovery: {
		"Tch, Ethernet finally came back. Not that I was waiting for it or anything!",
		"B-baka! Ethernet is back online. Switching back now, don't dare think I enjoyed the Wi-Fi!",
		"About time! Real cables are so much better anyway... not that Wi-Fi was bad or anything...",
		"Ethernet restored! You should thank me for keeping your streams from buffering, hmph!",
		"Back to the primary connection. Everything is as it should be, dummy!",
	},
	QuoteForcePrimary: {
		"Fine! Force Ethernet it is! Stop bossing me around, baka!",
		"Forced primary link active. If the cable is unplugged, that's your own fault!",
		"You want Ethernet so badly? Here, take it! Don't come crying to me if packets drop!",
	},
	QuoteForceSecondary: {
		"You forced Wi-Fi?! D-do you even know what you're doing, dummy?!",
		"Secondary link forced! I-if that's what you really want, I won't stop you!",
		"Wi-Fi locked. It's not like I wanted you to pick it anyway...",
	},
	QuoteAutoMode: {
		"Auto failover resumed. Just leave it to me, you clumsy user!",
		"Back to auto mode! I'll watch the lines, so don't you worry your little head!",
		"Fine, I'll take care of the routing myself. You'd probably mess it up anyway!",
	},
	QuoteBothDown: {
		"E-everything is down?! What did you do, idiot?! I can't reach anything!",
		"No Ethernet AND no Wi-Fi?! Are you trying to make me cry?! Fix your connection right now!",
		"Total packet blackout! I-it's so quiet... where did all your traffic go?!",
	},
	QuoteHealthy: {
		"Everything is running smoothly... N-not because I tried hard for you or anything!",
		"Connection stable. Don't look at me like that, I'm just doing my job!",
		"Packets routed cleanly. You better be grateful, baka!",
		"0% packet loss! See? I'm completely reliable when you don't mess things up!",
	},
	QuoteDegraded: {
		"Ugh, latency is spiking! The connection is being so stubborn today!",
		"Packets are dropping! D-don't look at me, it's the ISP's fault!",
		"Tch, the line is getting messy. Hang on, I'm watching it closely!",
	},
}

var quotesID = map[Category][]string{
	QuoteFailover: {
		"B-bukan berarti aku mau pakai Wi-Fi ya, kabelnya aja yang putus! Jangan salah paham, b-baka!",
		"Kabelnya nge-ghosting aku... y-ya udah, hotspot kamu yang aneh itu aja deh! Tapi cuma karena terpaksa!",
		"Hmph! Koneksi cadangan aktif. Bukan karena aku suka Wi-Fi kamu, cuma biar paketmu tetap hidup!",
		"Kabelnya copot?! S-serius?! Jangan salahin aku kalau ping kamu naik di Wi-Fi!",
		"Ya udah! Sementara lewat Wi-Fi dulu! Tapi kabelnya harus cepat balik, atau aku beneran marah!",
	},
	QuoteRecovery: {
		"Cih, kabelnya akhirnya balik. Bukan berarti aku nungguin ya!",
		"B-baka! Kabel udah online lagi. Aku balik sekarang, jangan kira aku menikmati Wi-Fi tadi!",
		"Akhirnya! Kabel asli emang jauh lebih enak... bukan berarti Wi-Fi jelek sih...",
		"Kabel pulih! Harusnya kamu terima kasih karena streaming-mu nggak buffering, hmph!",
		"Balik ke koneksi utama. Semua kembali normal, dasar bodoh!",
	},
	QuoteForcePrimary: {
		"Iya iya! Paksa kabel! Berhenti nyuruh-nyuruh aku, baka!",
		"Kabel dipaksa aktif. Kalau kabelnya copot, itu salahmu sendiri!",
		"Segitu maunya pakai kabel? Nih, ambil! Jangan nangis ke aku kalau paketnya hilang!",
	},
	QuoteForceSecondary: {
		"Kamu maksa Wi-Fi?! K-kamu ngerti nggak sih yang kamu lakuin?!",
		"Koneksi cadangan dipaksa! K-kalau itu maumu, aku nggak akan larang!",
		"Wi-Fi dikunci. Bukan berarti aku pengen kamu milih itu juga sih...",
	},
	QuoteAutoMode: {
		"Failover otomatis aktif lagi. Serahin aja ke aku, dasar ceroboh!",
		"Balik ke mode auto! Aku yang jaga jalurnya, kamu nggak usah pusing!",
		"Ya udah, routing aku urus sendiri. Kamu paling juga bikin berantakan!",
	},
	QuoteBothDown: {
		"S-semuanya putus?! Kamu ngapain sih?! Aku nggak bisa nyambung ke mana-mana!",
		"Kabel mati DAN Wi-Fi mati?! Kamu mau bikin aku nangis?! Benerin koneksimu sekarang!",
		"Paket gelap total! S-sepi banget... trafikmu pada ke mana?!",
	},
	QuoteHealthy: {
		"Semuanya lancar... B-bukan karena aku berusaha keras buat kamu ya!",
		"Koneksi stabil. Jangan liatin aku gitu, aku cuma kerja doang!",
		"Paket lewat dengan rapi. Kamu harus bersyukur, baka!",
		"0% packet loss! Liat kan? Aku bisa diandalkan kalau kamu nggak ngacak-ngacak!",
	},
	QuoteDegraded: {
		"Ugh, latency-nya naik! Koneksinya keras kepala banget hari ini!",
		"Paketnya pada hilang! J-jangan liat aku, itu salah ISP!",
		"Cih, jalurnya mulai kacau. Tahan dulu, aku pantau terus!",
	},
}
