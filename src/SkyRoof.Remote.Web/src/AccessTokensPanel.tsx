import { useState, type FormEvent } from 'react';

type AccessToken = { id: string; name: string; expiresUtc: string; revokedUtc: string | null };
type CreatedToken = { id: string; token: string; expiresUtc: string };

async function tokenRequest(path = '', init?: RequestInit) {
  const response = await fetch('/api/v1/auth/tokens' + path, {
    ...init, credentials: 'include', cache: 'no-store'
  });
  if (!response.ok) throw new Error('Access token HTTP ' + response.status);
  return response;
}

function TokenRow({ token, busy, revoke }: {
  token: AccessToken; busy: boolean; revoke: (id: string) => void;
}) {
  const state = token.revokedUtc ? 'REVOKED' : Date.parse(token.expiresUtc) <= Date.now() ? 'EXPIRED' : 'ACTIVE';
  return <li className="token-row">
    <span>{token.name}<small>{state} · {new Date(token.expiresUtc).toLocaleString()}</small></span>
    <button disabled={busy || !!token.revokedUtc} onClick={() => revoke(token.id)}>REVOKE {token.name}</button>
  </li>;
}

export function AccessTokensPanel() {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const [tokens, setTokens] = useState<AccessToken[]>([]);
  const [created, setCreated] = useState<CreatedToken | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  async function refresh() {
    setTokens(await (await tokenRequest()).json() as AccessToken[]);
  }

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setError('');
    try { await action(); }
    catch (err) { setError(String(err)); }
    finally { setBusy(false); }
  }

  function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    void run(async () => {
      const response = await tokenRequest('', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: name.trim() })
      });
      setCreated(await response.json() as CreatedToken);
      setName('');
      await refresh();
    });
  }

  function revoke(id: string) {
    void run(async () => {
      await tokenRequest('/' + encodeURIComponent(id), { method: 'DELETE' });
      if (created?.id === id) setCreated(null);
      await refresh();
    });
  }

  return <>
    <button disabled={open} onClick={() => { setCreated(null); setOpen(true); void run(refresh); }}>DESKTOP ACCESS</button>
    {open && <section className="token-dialog" role="dialog" aria-label="Desktop access tokens">
      <header><h2>Desktop access tokens</h2><button disabled={busy} onClick={() => { setCreated(null); setOpen(false); }}>CLOSE</button></header>
      <p>Create a token for the SkyRoof Windows remote client. It expires after 30 days.</p>
      <form onSubmit={create}>
        <label>Desktop token name<input required value={name} onChange={event => setName(event.target.value)} /></label>
        <button disabled={busy || !name.trim()} type="submit">CREATE TOKEN</button>
      </form>
      {created && <div className="token-secret">
        <label>New access token<input readOnly value={created.token} onFocus={event => event.currentTarget.select()} /></label>
        <p>Copy this token now. It cannot be retrieved again.</p>
      </div>}
      <button disabled={busy} onClick={() => void run(refresh)}>REFRESH</button>
      {busy && <p role="status">Working…</p>}
      {error && <p className="error" role="alert">{error}</p>}
      {!busy && !tokens.length && <p>No access tokens.</p>}
      <ul>{tokens.map(token => <TokenRow key={token.id} token={token} busy={busy} revoke={revoke} />)}</ul>
    </section>}
  </>;
}
