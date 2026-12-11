# Multi-link game mode: Tencent Lighthouse terms and Indonesian rules

Researched 2026-12-11. This is general information, not legal advice.

Labels: **[Fact]** = read in the cited primary source. **[Secondary]** = from a search summary or non-official site, not verified. **[Inference]** = my reading. Quotes are from fetched text; OCR errors and ligatures in the PDFs/HTML were cleaned. Tencent's English pages are marked "AI-Translated".

## Verdicts

| Question | Verdict |
|---|---|
| Running the relay on **Lighthouse** (both self-hosted and paid) | **Restricted, leaning forbidden** until Tencent confirms in writing |
| Reselling / serving third parties on Tencent Cloud generally | Allowed only as part of your own application; raw resale forbidden |
| 512 GB quota | Outbound only; overage is billed per GB (confirmed) |
| Lighthouse "non-commercial only" | No such rule found; positioned for lightweight workloads |
| Liability for end-user abuse | Yours, fully, with indemnity |
| PSE registration for paid service (b) | **Required** |
| Telecom licence for (b) | **Unclear**; high-consequence if the answer is yes |
| UU PDP | Applies |
| VPN-specific rules | None found; general content and telecom rules still apply |

**Bottom line [Inference]:** do not launch, and do not tell self-hosters to use Lighthouse, before getting Tencent's written answer. For (b), get an Indonesian telecom lawyer's classification first, and expect to need a legal entity.

---

## 1. Tencent Cloud / Lighthouse

### 1.1 Tunneling / proxy: the main blocker

**[Fact]** [Lighthouse > Instance Package](https://www.tencentcloud.com/document/product/1103/41264) (updated 2026-06-02):

> "You are prohibited from deploying and running the following types of services on Lighthouse. For violators, we will take actions such as issuing alarms, suspending, and terminating services. Violations include, but are not limited to: Do not deploy or run traffic tunneling or illegal proxy services using Lighthouse instances. Do not deploy or run PCDN or other content delivery services using Lighthouse instances."

**[Fact]** [Chinese version](https://cloud.tencent.com/document/product/1207/44755) (updated 2026-11-11, mainland site):

> "使用轻量应用服务器实例部署并运行流量穿透或非法代理服务。"
> (deploying and running "流量穿透" or illegal proxy services)

It adds a third catch-all item: "使用轻量应用服务器实例从事其他危害网络安全和网络秩序的行为。" (other acts harming network security and order).

**[Inference]**
- A relay that receives client UDP, de-duplicates and NATs it to a third server is functionally a tunnel plus proxy.
- Stricter reading: "非法" (illegal) appears to qualify only "proxy", so the "流量穿透" ban has no "illegal" qualifier.
- Narrower reading: separately, "流量穿透" often means NAT/intranet traversal rather than any tunnel. Only Tencent can settle this.
- The note sits under the Razor Speed Bundle section of the page but says "on Lighthouse", so assume it covers Starter too.
- Mode (a) is affected equally: a user self-hosting on Lighthouse would carry the same risk on their own account.

**[Fact]** [Acceptable Use Policy](https://www.tencentcloud.com/document/product/301/9245) (updated 2026-07-14), a further discretionary ground. You may not use Tencent Cloud for:

> "operating any Systems or services on (or that connect to) Tencent Cloud that are prohibited by us, at our sole discretion."

No VPN-specific ban was found in the ToS or AUP. (The ToS "reverse proxy" wording is in the PRC Service Region Terms and does not apply to Jakarta.) I found no Indonesia-region-specific Tencent terms.

### 1.2 Resale and serving third parties

**[Fact]** [Terms of Service](https://www.tencentcloud.com/document/product/301/9248) (updated 2025-12-04), §7(c) Restrictions. You will not:

> "(iii) use the Services as benchmarking or in any manner that is competitive with the Services; (iv) sublicense, resell, or distribute any or all of the Services separate from any integrated Application; or (v) access the Services in a manner intended to avoid incurring Fees or otherwise avoiding usage limitations."

§1 defines Applications as applications you create or run on the Services, "including any source code written by or on behalf of you". §4(b):

> "Any entities or individuals that access the Services under your Account or an Application are referred to in these Terms as 'End Users'."

**[Inference]**
- Selling access to your own relay software (an Application with End Users) is not raw resale and is contemplated by the ToS. Selling "X GB on my server" with nothing of your own would be.
- (iii) is broad. Tencent sells its own acceleration products, so ask about it.
- The AUP line "directly or indirectly charge others for use or access to Tencent Cloud Software" concerns Tencent's software (SDKs, tools), not your hosted service.

**[Fact]** §3: Indonesia falls under "Rest of the world": contracting entity Tencent Cloud International Pte. Ltd., Singapore law. §13(e): SIAC arbitration, subject to region-specific exceptions.

### 1.3 Quota, bandwidth, overage

**[Fact]** [Billing Overview](https://www.tencentcloud.com/document/product/1103/41403):

> "data transfer plans, which counts only the instance outbound data transfer. The data transfer plan will be reset every natural month from the time of instance purchase"
> "Exceeded the limit: The excessive data transfer is billed by usage."
> "all instances that exceed the monthly data transfer limit will transfer data and be deducted normally within 2 hours, but after that, they will be suspended" (when the account has overdue payments)

- So: no automatic throttling is described. Overage is a charge, settled hourly; suspension follows if the account is unpaid. Unused quota is not refunded.
- The reset follows the billing cycle, not necessarily the calendar month.
- **[Fact]** Package bandwidth is an outbound cap; for packages over 10 Mbps inbound is equal to it ([Instance Package](https://www.tencentcloud.com/document/product/1103/41264)).

**[Inference] Relay quota maths:** everything the relay sends is outbound. With U = player-to-game bytes, D = game-to-player bytes and 2 links, outbound ≈ U (forwarded once after de-dup) + 2·D (duplicated back), plus encapsulation overhead. Example with assumed U = 40, D = 150 MB/h: 340 MB/h, about 1,500 player-hours per 512 GB. Measure real games before pricing. Alert on usage and hard-cap per user, or overage lands on you.

### 1.4 Lighthouse vs CVM

**[Fact]** Starter/General types "are suitable for supporting lightweight, low-load, and moderately-trafficked application scenarios, such as small websites, Web applications, blogs, forums, and cloud-based development/testing/learning environments." ([source](https://www.tencentcloud.com/document/product/1103/41264))

**[Inference]** That is positioning, not a ban on commercial use. No clause requiring CVM for commercial services was found. The tunneling note is written for Lighthouse; I did **not** review CVM-specific terms, so CVM is a candidate fallback to confirm, not a confirmed one.

### 1.5 Liability for end-user abuse

**[Fact]** [ToS](https://www.tencentcloud.com/document/product/301/9248):
- §4(a): "you shall be responsible for any use of the Account or Services and all activities that occur under your Account, regardless of whether the activities are authorized or undertaken by you, your employees or a third party (including your contractors, agents and/or End Users)"
- §7(a): "you are responsible for all use of the Services by End Users"
- §4(d): if use could "result in any legal or regulatory liability to Tencent", Tencent "may immediately and without prior notice to you, restrict or suspend your Account"
- §11: you "will defend, indemnify and hold harmless Tencent" against claims from "you or your End Users' use of the Services"
- §7(b): you are "solely responsible for the processing of any Personal Data in respect of End Users"; §7(d) requires End Users to acknowledge a privacy notice that, among other things, "notifies users that you use the Services".

---

## 2. Indonesia, for the paid service (b)

### 2.1 PSE registration: required

**[Fact]** [Permenkominfo 5/2020](https://jdih.komdigi.go.id/produk_hukum/unduh/id/759/t/peraturan+menteri+komunikasi+dan+informatika+nomor+5+tahun+2020):
- Art. 1(6): PSE Lingkup Privat is operation of an electronic system "oleh orang, badan usaha, dan masyarakat" (individuals included).
- Art. 2(1): "Setiap PSE Lingkup Privat wajib melakukan pendaftaran."
- Art. 2(2)(b)(1): includes systems with a portal, site or app used to "menyediakan, mengelola, dan/atau mengoperasikan penawaran dan/atau perdagangan barang dan/atau jasa" (offer or trade goods/services); (b)(6) covers personal-data processing linked to electronic transactions.
- Art. 2(3): register **before** users start using the system.
- Art. 3(2): apply via OSS. Art. 3(3)-(4): describe the system, domain/server IP, business model, personal data processed, processing location, and undertake to give lawful access.
- Art. 7(2): not registering leads to "Pemutusan Akses" (access blocking).
- Art. 2(4): for ISPs, registration happens through their licensing.

**[Fact]** It was amended in 2021 (changing the Art. 47 transition deadline), per the [JDIH abstract](https://jdih.komdigi.go.id/produk_hukum/abstrak/450). **[Secondary]** That amendment is Permenkominfo 10/2021. My searches turned up no later amendment to Permenkominfo 5/2020 (not proof there is none). The underlying rule is PP 71/2019; its [BPK page](https://peraturan.bpk.go.id/Details/122030/pp-no-71-tahun-2019) shows status "Berlaku" and lists no amending or revoking regulation (I did not read the PP text). The ministry is now Komdigi.

**[Fact, abstract only]** [Permenkomdigi 15/2025](https://jdih.komdigi.go.id/produk_hukum/abstrak/535) (in force 2025-10-22) sets business standards for telecom and electronic-system licensing under PP 28/2025 and revoked Permenkominfo 3/2021. **Its annexes were not reviewed** and may affect the current procedure.

**Process and cost:** OSS account, NIB, then PSE registration; domestic applicants supply NIK, NPWP and a system description **[Secondary]**. **Fee: unverified.** The official guide pages ([requirements](https://pse.komdigi.go.id/panduan/persyaratan-pendaftaran-pse-lingkup-privat-domestik), [steps](https://pse.komdigi.go.id/panduan/tahapan-pendaftaran-pse-lingkup-privat-domestik)) refused connections. Helpdesk: layanan.pseprivat@mail.komdigi.go.id **[Secondary]**.

**Duties that come with it [Fact]:**
- Art. 21: give access to systems/data for supervision and law enforcement, per procedure.
- Art. 36(1): provide traffic data and subscriber information on a formal law-enforcement request. Art. 1(18) counts IP addresses, route, start/end time and data size as traffic data.
- Art. 9(2): service instructions in Indonesian.

### 2.2 Is it a telecom / internet service?

**[Fact]**
- [UU 36/1999](https://peraturan.bpk.go.id/Details/45357/uu-no-36-tahun-1999) Art. 1(7): "Jasa telekomunikasi adalah layanan telekomunikasi untuk memenuhi kebutuhan bertelekomunikasi dengan menggunakan jaringan telekomunikasi".
- Art. 8(1): telecom services may be provided by **legal entities** (BUMN, BUMD, private business entity, cooperative), not individuals.
- Art. 11(1) as amended by [UU 6/2023](https://peraturan.bpk.go.id/Details/246523/uu-no-6-tahun-2023) Art. 71: operation only "setelah memenuhi Perizinan Berusaha dari Pemerintah Pusat".
- Art. 47 as amended: violating Art. 11(1) carries up to **10 years** and/or **Rp1,500,000,000**.
- Permenkominfo 13/2019 Art. 1(21) as amended by [Permenkominfo 1/2021](https://jdih.komdigi.go.id/produk_hukum/unduh/id/760/t/peraturan+menteri+komunikasi+dan+informatika+nomor+1+tahun+2021) (current status not checked): "Layanan Sistem Komunikasi Data" is a telecom service providing "komunikasi data untuk berbagai kebutuhan tertentu yang diselenggarakan dengan jaminan ketersambungan, kualitas, dan keamanan."
- [Permenkominfo 5/2021](https://jdih.komdigi.go.id/produk_hukum/unduh/id/768/t/peraturan+menteri+komunikasi+dan+informatika+nomor+5+tahun+2021) lists "Virtual Private Network" as a **feature tested for data-communication-system licensees**. (I did not check its later amendments.)

**KBLI 2025 candidates** (KBLI 2020 codes such as 61921/61922/61929 are superseded; **[Secondary]** 61929 has no direct successor, per a third-party converter):

| Code | Official scope | Fit **[Inference]** |
|---|---|---|
| [61105](https://oss.go.id/en/kbli/detail/ed077168-f611-59a9-9373-fcb1e71a6efe) Sistem Komunikasi Data (was 61922) | Telecom data-communication service, IP or non-IP, with guaranteed connectivity, quality, security | Biggest risk: a failover/acceleration relay could be read this way. Full telecom licence |
| [61104](https://oss.go.id/en/kbli/detail/5c4bfd55-4ab5-5290-a110-977bf8922aa1) ISP | Internet access by operators owning infrastructure | Unlikely: users already have internet |
| [61201](https://oss.go.id/en/kbli/detail/715fc525-b1cb-557f-a7ac-dcc639aa5f6e) Resale of telecom services | Resale under cooperation with a licensed operator, under its brand, billing, IPs and ASN | Unlikely unless you partner with an operator |
| [6190](https://oss.go.id/en/kbli/detail/8751e26b-4df3-5382-8a3d-6799132d8ff3) Other telecom (61909) | Value-added telecom (VoIP without facilities, premium SMS, satellite apps, etc.) | Possible catch-all, not an obvious match |
| 63900 / group 62 (software, platform) **[Secondary]** | Digital platform / information services | Best case if it is treated as a software application, not telecom. 63900 is only one candidate: OSS's [conversion page](https://oss.go.id/id/kbli/konversi/63122) says old code 63122 was split into 33 codes |

**[Inference]** The argument for "not telecom": it is a software service running over the user's existing ISP connections, carrying only listed games' packets, giving no general internet access. The argument against: it carries third parties' data for payment. Avoid marketing it as "VPN", "internet access" or "guaranteed connection/quality" until classified. No regulator statement on game accelerators was found.

### 2.3 Personal data (UU PDP 27/2022)

**[Fact]** [UU 27/2022](https://peraturan.bpk.go.id/Details/229798/uu-no-27-tahun-2022):
- Art. 1(1): personal data is data about a person identified or identifiable alone or combined with other information, directly or indirectly.
- Art. 19: controllers include "Setiap Orang", so individuals are covered.
- Art. 20(1): "Pengendali Data Pribadi wajib memiliki dasar pemrosesan Data Pribadi." (bases include explicit consent and contract, 20(2)).
- Art. 21: when relying on consent, disclose legality, purpose, data types, retention, processing period and rights.
- Art. 16(2): limited, purpose-bound, secure processing; delete after retention.
- Arts. 35, 36, 39: security, confidentiality, prevent unauthorised access.
- Art. 46(1): on a breach, written notice within "3 x 24 jam" to the subject and the authority.
- Arts. 34, 53: impact assessment for high-risk processing; a DPO where the core activity needs regular systematic large-scale monitoring.
- Art. 56: conditions for transfer outside Indonesia (matters if account or log data leaves the country).
- Art. 57: administrative sanctions including fines up to 2% of annual revenue.
- Art. 74: two-year adjustment period from enactment (2022), now over.

**[Secondary]** Implementing regulation PP 33/2026 was enacted 2026-07-16 and reportedly takes effect **2027-01-16**; the PDP authority was still not formed as of October 2026 ([summary](https://siplawfirm.id/resources/pp-33-2026-pelindungan-data-pribadi), [Kompas](https://www.kompas.id/artikel/peraturan-pelaksana-uu-pdp-akhirnya-terbit-lembaga-pengawas-masih-dinanti)). Read the PP before launch.

**[Inference]** Account data, client IPs, session times, byte counts and destination game servers are personal data. Do not log payloads. Keep only what quota billing, abuse handling and lawful requests need, with a stated retention period.

### 2.4 VPN rules

- No VPN-specific regulation or VPN provider licence was found. Absence in my search is not proof of absence.
- **[Fact]** Permenkominfo 5/2020 Art. 9(3)-(4): a private PSE must ensure its system does not facilitate prohibited content, including content that "memberitahukan cara atau menyediakan akses" (explains how to, or provides access to) prohibited material; Art. 9(6): non-compliance leads to access blocking.
- **[Inference]** A relay that could be used to bypass Indonesian blocking is exposed under this. Enforce a server-side destination allowlist (known game server ranges/ports), not just client-side split tunnelling. This also limits abuse from your IP and keeps the "not a VPN" position credible.

---

## 3. Comparable services (quick look only)

- **GearUP** **[Fact]** [User Agreement](https://www.gearupbooster.com/license/user-agreement.html): "We may store, process, and transmit your data on servers outside of the region where you are located." Users must not "host or stream the Services or Software" or "allow third parties not acting on your behalf to access the Services or Software".
- **Mudfish** **[Fact]** [Terms](http://www.mudfish.net/agreement/tos) (dated 2013): brands itself "Mudfish Cloud VPN"; prohibits malicious activity and sharing account details; may close accounts without notice or reason. **[Secondary]** Its [compensation policy](https://docs.mudfish.net/v3/en/docs/mudfish-policy/bounty-policy/) mentions nodes shut down due to a hosting provider's policy.
- **ExitLag**: [terms](https://exitlag.com/terms-of-service) returned HTTP 403; not reviewed.
- How any of them contract with hosting providers or hold Indonesian licences or PSE registration was not checked. Their existence does not show this is permitted for you.

---

## Open questions and who to ask

| Question | Ask |
|---|---|
| Does the tunneling/proxy ban cover this relay? Is CVM different? | Tencent Cloud ticket (ticket below); legal: cloudlegalnotices@tencent.com (listed in the AUP) |
| Telecom licence or not; which KBLI | Komdigi (Direktorat Jenderal Infrastruktur Digital; portal e-telekomunikasi.komdigi.go.id; confirm the right unit) and a telecom lawyer |
| PSE fee, individual vs entity registration | PSE helpdesk |
| PDP duties under PP 33/2026 | Lawyer / Komdigi |
| Game publishers' stance on relays/NAT (account bans, many players sharing one IP) | Each game's ToS; **not researched** |
| Tax (income, VAT/PMSE), consumer protection, payment gateway terms | **Not researched**; accountant/lawyer |

### Suggested Tencent ticket

> Subject: Is a game-traffic UDP relay permitted on Lighthouse (Jakarta)?
>
> I plan to run my own open-source software on a Lighthouse instance in Jakarta. It receives UDP packets from a user's PC over two connections (Ethernet and Wi-Fi), removes duplicates, and forwards them with NAT to online game servers, and the reverse for replies. Only an allowlist of game destinations is forwarded; it is not a general VPN or web proxy and does no content distribution.
>
> The Lighthouse Instance Package page prohibits "traffic tunneling or illegal proxy services". Please confirm in writing:
> 1. Is this permitted on Lighthouse for (a) my personal use, (b) users self-hosting it on their own accounts, and (c) a paid subscription I sell to third-party users in Indonesia, with per-user data quotas?
> 2. If not permitted on Lighthouse, is it permitted on CVM? Are there other product terms I must follow?
> 3. Does (c) conflict with Terms of Service section 7(c)(iii) "competitive with the Services" or (iv) resale?
> 4. Do you require any licence, registration or notice from me for (c)?
> 5. Please confirm that only outbound traffic counts against the monthly package, and the out-of-plan price per GB in Jakarta.

---

## Checklist before launching the paid service

- [ ] Tencent written answer on the ticket; otherwise pick a host whose terms expressly allow relays.
- [ ] Until then, do not recommend Lighthouse to self-hosters; tell them to check their provider's tunneling/proxy rules.
- [ ] Lawyer / Komdigi opinion: telecom service (61105 or other) or software application.
- [ ] Set up the business entity (required if telecom, per UU 36/1999 Art. 8), NPWP, NIB with the confirmed KBLI 2025 code; telecom licence if required.
- [ ] Register as PSE Lingkup Privat before the first paying (or beta) user.
- [ ] Privacy notice and ToS in Indonesian: data collected, purpose, retention, Tencent as processor/host, user rights, acceptable use.
- [ ] Lawful basis and consent record; retention schedule; breach runbook (3 x 24 h); impact assessment; check DPO need; review PP 33/2026.
- [ ] Contact point and process for law-enforcement and abuse requests.
- [ ] Server-side game destination allowlist, per-user authentication, rate limits and quota hard stop; no payload logging; no open relay.
- [ ] Monthly outbound usage alarm and overage budget; price from measured traffic.
- [ ] Check target games' terms; tax and consumer-protection advice.
