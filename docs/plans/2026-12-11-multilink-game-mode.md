# Multi-link game mode (parked)

Status: parked on 2026-12-11. Brainstorm only; no approach chosen, no design approved.
Companion: [research on Tencent Lighthouse terms and Indonesian rules](2026-12-11-multilink-tos-research.md).

## Intent

Reduce RTO (packet loss) and ping spikes in online games by sending every game packet over two or more local links at once, through a relay that de-duplicates them, so the game sees one stable IP. Tagline: stable ping, almost no RTO (not lower ping).

## Decided so far

- v1 is game mode only (packet duplication across all links). Bonding for download/upload speed is dropped from this plan.
- v1 is self-hosted relay only. A paid, quota-limited service may come later, after legal checks (see research).
- Pairing with per-device keys (X25519, WireGuard style) from day one; a paid service later only adds accounts that issue pairing codes and quotas.
- Traffic selection per application (the game's .exe), not per destination IP and not all traffic.
- First test game: Helldivers 2 (PC, EasyAntiCheat). Phone games through the PC hotspot: future feature.
- Client falls back to the direct path automatically when the relay is down.

## Technical notes from the discussion

- Real multi-link needs a relay: the game server must see one IP. With one link the relay only adds a hop.
- Gain depends on independent links: loss on both = p1 x p2 (2% and 3% -> 0.06%). Same router/ISP only covers Wi-Fi/cable faults. Best pair: Ethernet (home ISP) + phone hotspot over USB tethering. Warn when all links share a gateway/ISP.
- Average ping stays the same or rises 1-5 ms when the relay sits on the path (Jakarta en route to Singapore); a detour adds more. Jitter and spikes drop.
- Helldivers 2 is peer-to-peer (from memory, verify): the relay NAT must be endpoint-independent (full cone) so peers can reach the player, including when hosting. A destination allowlist cannot work for P2P games; restrict by port/quota instead.
- Data plane: thin custom UDP protocol, Noise/WireGuard-style crypto, sequence numbers for de-duplication, no retransmission, no congestion control. Can listen on UDP 443 to pass office firewalls. QUIC rejected for the data plane (retransmission and congestion control hurt games; DATAGRAM frames are still congestion controlled; multipath QUIC is a draft). Control plane (pairing, status, quota): plain HTTPS.
- Client capture: wintun (signed, redistributable) plus a per-process selector. Risk: packet-capture drivers like WinDivert can look like a lag-switch cheat to anti-cheat. Test against EasyAntiCheat first.
- Capacity estimate on a 2 vCPU / 2 GB / 512 GB-month / 20 Mbps Lighthouse (rough, measure per game): ~0.3-0.6 Mbps and ~60-120 MB/hour outbound per gamer on two links -> ~25-40 concurrent gamers, ~4,000-8,000 play hours/month. Quota binds before CPU/RAM. Lighthouse counts outbound only.

## Blockers (why it is parked)

- Tencent Lighthouse forbids "traffic tunneling or illegal proxy services" (Instance Package page), which covers this relay even for personal use. Options: Tencent support ticket (draft in the research doc), or a separate VPS from a provider that explicitly allows personal VPN use (not researched yet).
- Paid service in Indonesia: PSE registration required, UU PDP applies, possible telecom classification (KBLI 61105, requires a legal entity). Needs a telecom lawyer or Komdigi opinion before launch.

## Next steps when resumed

1. Pick a host: Tencent's written answer, or research VPS providers in Jakarta/Singapore that allow personal VPN.
2. Lay out 2-3 build approaches (mainly the per-process capture method vs EasyAntiCheat), choose one, write the design doc.
3. Spike: relay + two links + Helldivers 2, measured with traceroute/MTR and Ping Tracer before and after.
