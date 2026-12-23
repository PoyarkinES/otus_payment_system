import { expect, it } from 'vitest';

import { handlers } from './handlers';
import { server } from './server';

const api = 'http://localhost:8080';

it('records a demo transfer once and shows the debit in both wallet and history', async () => {
    server.use(...handlers);
    const headers = { Authorization: 'Bearer mock-access-token' };
    const body = JSON.stringify({
        toUserId: '00000000-0000-4000-8000-000000000003',
        amount: 25.5,
        currency: 'RUB',
    });
    const create = () =>
        fetch(api + '/api/transfers', {
            method: 'POST',
            headers: {
                ...headers,
                'Content-Type': 'application/json',
                'Idempotency-Key': 'demo-payment',
            },
            body,
        });
    const result = await create();
    expect(result.status).toBe(202);
    const { transferId } = await result.json();
    expect((await (await create()).json()).transferId).toBe(transferId);
    const detail = await fetch(api + '/api/transfers/' + transferId, { headers });
    expect(await detail.json()).toMatchObject({ id: transferId, status: 'Completed' });
    const history = await fetch(api + '/bff/transfers', { headers });
    expect((await history.json()).transfers).toHaveLength(1);
    const summary = await fetch(api + '/bff/wallets', { headers });
    const { wallets } = await summary.json();
    expect(wallets[0].available).toBe(84224.5);
    expect(wallets[0].recentOperations[0]).toMatchObject({
        referenceId: transferId,
        type: 'TransferOut',
        amount: 25.5,
    });
});
