# Готовые сообщения операторам

Не отправлены. Требуются только ответы на архитектурные блокеры, без передачи ID пользователя, друзей или credentials.

## BeatLeader

Hi! I'm researching read-only authentication for BoardX, an independent Steam-only Beat Saber leaderboard UI, targeting games 1.40.8 and 1.44.1. BoardX never submits scores, implements Upload Trust, copies another mod's cookies, or runs its own backend.

The intended authenticated feature is supporter ratings through the existing `GET /leaderboard/{hash}/{difficulty}/{mode}` endpoint, with the user's existing ShowAllRatings setting unchanged.

Could you confirm:

1. Is an independent BoardX cookie session through the Steam-ticket sign-in endpoint an approved integration? Is application registration required?
2. What supported proof acquisition method and Steam ticket identity should a third-party in-process mod use? The installed 1.40.8 game path discards its web-ticket handle; 1.44.1 caches a game-owned proof for `oculus-xplat-backend`. Neither examined callback filters by ticket handle, so we are avoiding separate raw-ticket generation and platform patches.
3. Is sharing the game-owned proof with an independent BL read-only session permitted and supported? Who owns cancellation, and when may the proof be released?
4. Are independent cookie sessions guaranteed not to invalidate or modify the original mod's session? We will disconnect locally and never call server logout.
5. What read-only signal should clients use to detect current rating entitlement and its revocation, without changing account settings or inferring entitlement from null/zero stars?

If the independent route is unsupported, would you prefer an explicitly attributed read-only adapter on the original client, or a native OAuth flow without a confidential client secret/backend?

## ScoreSaber

Hi! I'm researching original ScoreSaber Friends semantics for BoardX, an independent Steam-only leaderboard UI. BoardX never submits scores, implements Upload Trust, copies game-session keys, or imitates an official client.

We have verified that the installed 3.4.2 clients obtain their auth friends input from Steam and that the anonymous legacy `friends` filter accepts explicit player IDs. We have not assumed that these are the server's complete Friends semantics.

Could you clarify:

1. For v2 `pivot=friends`, is the set exclusively the latest platform-friends snapshot, or does it include follows, linked/primary identities, server-side relationships, or the viewer? Is the snapshot stored per account or per game session, and does authentication replace or merge it?
2. Is legacy `friends=<IDs>` guaranteed equivalent to original v2 Friends for a complete approved set? What are the guarantees for active realm, Hide NA, tie-breaking, totals, global rank versus subset position, and the separate playerScore/You?
3. Is independent read-only `/api/v2/game/auth` allowed without Upload Trust metadata, and does it require registration? Could a second session invalidate the official client or change its Friends snapshot? What expiry/renewal contract applies?
4. Is there an approved OAuth scope/flow for Friends, or an official read-only integration interface? The public schema currently lists identity scopes; the published OAuth announcement says apps require approval.
5. What is the supported accuracy mapping for legacy scores across scoring versions and modifiers? We will not assume `baseScore / maxScore` is universally correct from a small unmodified sample.

We have not issued any new game authentication requests. We can share anonymized comparison counts and exact installed assembly fingerprints, without credentials or the user's friend list.
