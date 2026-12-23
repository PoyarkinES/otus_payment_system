import { expect, it } from 'vitest';
import { handlers } from './handlers';
import { server } from './server';

const api = 'http://localhost:8080';
const identity = api + '/api/identity';

async function login(email: string) {
    return fetch(identity + '/auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email, password: 'demo-password' }),
    });
}

it('keeps the demo wallet on email change and enforces the admin status across logins', async () => {
    server.use(...handlers);
    await login('demo@otus.local');
    const before = await (await fetch(api + '/bff/me')).json();
    const update = await fetch(identity + '/users/me', {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: 'changed@example.test' }),
    });
    expect(update.status).toBe(204);
    const after = await (await fetch(api + '/bff/me')).json();
    expect(after).toMatchObject({
        email: 'changed@example.test',
        userId: before.userId,
        role: 'User',
    });
    const summary = await (await fetch(api + '/bff/wallets')).json();
    expect(summary.wallets[0].available).toBe(84250);
    const user = identity + '/users/' + before.userId;
    expect((await fetch(user + '/block', { method: 'POST' })).status).toBe(403);
    await login('admin@otus.local');
    expect((await fetch(user + '/block', { method: 'POST' })).status).toBe(204);
    expect(await (await fetch(user)).json()).toMatchObject({ status: 'Blocked' });
    expect((await login(after.email)).status).toBe(403);
    expect((await login(after.email.toUpperCase())).status).toBe(403);
    await login('admin@otus.local');
    expect((await fetch(user + '/unblock', { method: 'POST' })).status).toBe(204);
    expect((await login(after.email)).status).toBe(200);
});
