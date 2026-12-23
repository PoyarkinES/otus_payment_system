import { http, HttpResponse } from 'msw';

import {
    getBffHealthMockHandler,
    getBffMeMockHandler,
} from '@/shared/api/generated/endpoints/bff/bff.msw';
import type {
    BffTransferResult,
    BffWalletResult,
    BffWalletsResult,
} from '@/shared/api/generated/model';
import { demoOperations } from './demoOperations';

const demoId = '00000000-0000-4000-8000-000000000001';
const demoEmail = 'demo@otus.local';
const demoWalletId = '00000000-0000-4000-8000-000000000002';
const accessToken = 'mock-access-token';
let currentEmail = demoEmail;
const adminId = '00000000-0000-4000-8000-000000000004';
const accounts = new Map([
    [demoEmail, demoId],
    ['admin@otus.local', adminId],
]);
const blockedUsers = new Set<string>();
const transfers = new Map<string, BffTransferResult>();
const wallets = new Map<string, BffWalletResult>([
    [
        demoEmail,
        {
            id: demoWalletId,
            currency: 'RUB',
            available: 84250,
            held: 3500,
            total: 87750,
            status: 'Active',
            recentOperations: [...demoOperations],
        },
    ],
]);

function accountId(email: string) {
    const id = accounts.get(email) ?? crypto.randomUUID();
    accounts.set(email, id);
    return id;
}

function profile(email: string) {
    const userId = accountId(email);
    return {
        userId,
        email,
        status: blockedUsers.has(userId) ? 'Blocked' : 'Active',
        createdAt: '2026-11-01T09:00:00Z',
    };
}

function tokens() {
    return {
        accessToken,
        refreshToken: 'mock-refresh-token',
        expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
        refreshExpiresAt: new Date(Date.now() + 30 * 86400_000).toISOString(),
    };
}

function integerParameter(params: URLSearchParams, key: string, fallback: number) {
    const values = params.getAll(key);
    if (values.length === 0) return fallback;
    if (values.length !== 1 || !/^[+-]?\d+$/.test(values[0].trim())) return NaN;
    return Number(values[0]);
}

function problem(status: number, title: string, detail: string) {
    return HttpResponse.json(
        { status, title, detail, type: `https://httpstatuses.io/${status}` },
        { status, headers: { 'Content-Type': 'application/problem+json' } },
    );
}

function outgoing() {
    const userId = accountId(currentEmail);
    return [...transfers.values()].reverse().filter((item) => item.fromUserId === userId);
}

export const handlers = [
    getBffHealthMockHandler({ status: 'ok', services: { gateway: 'ok', identity: 'ok' } }),
    getBffMeMockHandler(() => ({
        userId: accountId(currentEmail),
        email: currentEmail,
        role: accountId(currentEmail) === adminId ? 'Admin' : 'User',
    })),
    http.get('*/bff/wallets', ({ request }) => {
        const limit = integerParameter(new URL(request.url).searchParams, 'recentOperations', 5);
        if (!(limit >= 0 && limit <= 20)) {
            return problem(
                400,
                'Недопустимое количество операций.',
                'Параметр recentOperations должен быть от 0 до 20.',
            );
        }
        const wallet = wallets.get(currentEmail);
        return HttpResponse.json<BffWalletsResult>({
            wallets: wallet
                ? [{ ...wallet, recentOperations: wallet.recentOperations.slice(0, limit) }]
                : [],
            totals: wallet
                ? [
                      {
                          currency: wallet.currency,
                          available: wallet.available,
                          held: wallet.held,
                          total: wallet.total,
                      },
                  ]
                : [],
        });
    }),
    http.get('*/api/wallets/:id/operations', ({ params, request }) => {
        if (request.headers.get('Authorization') !== `Bearer ${accessToken}`) {
            return new HttpResponse(null, { status: 401 });
        }
        const query = new URL(request.url).searchParams;
        const page = integerParameter(query, 'page', 1);
        const pageSize = integerParameter(query, 'pageSize', 20);
        if (!(page >= 1 && page <= 2147483647)) {
            return problem(400, 'Bad Request', 'Номер страницы должен быть не менее 1.');
        }
        if (!(pageSize >= 1 && pageSize <= 100)) {
            return problem(400, 'Bad Request', 'Размер страницы должен быть от 1 до 100.');
        }
        const wallet = [...wallets.values()].find(
            (item) => item.id === String(params.id).toLowerCase(),
        );
        if (!wallet) return problem(404, 'Not Found', 'Кошелёк не найден.');
        if (wallet !== wallets.get(currentEmail)) {
            return problem(403, 'Forbidden', 'Доступ к чужой истории запрещён.');
        }
        const history = wallet.recentOperations;
        const start = (page - 1) * pageSize;
        return HttpResponse.json({
            items: history.slice(start, start + pageSize),
            page,
            pageSize,
            totalCount: history.length,
            totalPages: Math.ceil(history.length / pageSize),
        });
    }),
    http.post('*/api/wallets', async ({ request }) => {
        const email = currentEmail;
        const { currency } = (await request.json()) as { currency: string };
        if (currency !== 'RUB') return new HttpResponse(null, { status: 400 });
        if (wallets.has(email)) {
            return HttpResponse.json(
                { status: 409, detail: 'Кошелёк с такой валютой уже существует.' },
                { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
            );
        }
        const wallet = {
            id: crypto.randomUUID(),
            currency,
            available: 0,
            held: 0,
            total: 0,
            status: 'Active',
            recentOperations: [],
        };
        wallets.set(email, wallet);
        return HttpResponse.json(wallet, { status: 201 });
    }),
    http.get('*/bff/transfers', ({ request }) => {
        const limit = integerParameter(new URL(request.url).searchParams, 'limit', 20);
        return HttpResponse.json({ transfers: outgoing().slice(0, limit) });
    }),
    http.get('*/api/transfers/:id', ({ params }) => {
        const transfer = outgoing().find((item) => item.id === params.id);
        return transfer
            ? HttpResponse.json(transfer)
            : problem(404, 'Not Found', 'Перевод не найден.');
    }),
    http.post('*/api/transfers', async ({ request }) => {
        const fromUserId = accountId(currentEmail);
        const wallet = wallets.get(currentEmail);
        const { toUserId, amount, currency } = (await request.json()) as Pick<
            BffTransferResult,
            'toUserId' | 'amount' | 'currency'
        >;
        const key = fromUserId + ':' + request.headers.get('Idempotency-Key');
        const previous = transfers.get(key);
        if (
            previous &&
            (previous.amount !== amount ||
                previous.toUserId !== toUserId ||
                previous.currency !== currency)
        ) {
            return problem(409, 'Conflict', 'Этот ключ уже использован для другого перевода.');
        }
        const id = previous?.id ?? crypto.randomUUID();
        if (!previous) {
            if (!wallet || wallet.available < amount)
                return problem(400, 'Bad Request', 'Недостаточно средств.');
            const createdAt = new Date().toISOString();
            const blocked = amount >= 900; // Порог локального FraudStub.
            transfers.set(key, {
                id,
                fromUserId,
                toUserId,
                amount,
                currency,
                createdAt,
                status: blocked ? 'Failed' : 'Completed',
                failureCode: blocked ? 'FraudBlocked' : null,
                completedAt: blocked ? null : createdAt,
            });
            if (!blocked) {
                const balanceBefore = wallet.total;
                wallet.available = Number((wallet.available - amount).toFixed(4));
                wallet.total = Number((balanceBefore - amount).toFixed(4));
                wallet.recentOperations.unshift({
                    id: crypto.randomUUID(),
                    referenceId: id,
                    type: 'TransferOut',
                    amount,
                    currency,
                    balanceBefore,
                    balanceAfter: wallet.total,
                    createdAt,
                    description: 'Перевод получателю',
                });
            }
        }
        return HttpResponse.json({ transferId: id, status: 'Created' }, { status: 202 });
    }),
    http.post('*/api/identity/auth/register', async ({ request }) => {
        const { email: input } = (await request.json()) as { email: string };
        const email = input.trim().toLowerCase();
        return HttpResponse.json({ userId: accountId(email), email }, { status: 201 });
    }),
    http.post('*/api/identity/auth/login', async ({ request }) => {
        const { email: input } = (await request.json()) as { email: string };
        const email = input.trim().toLowerCase();
        if (blockedUsers.has(accountId(email)))
            return problem(403, 'Forbidden', 'Пользователь заблокирован.');
        currentEmail = email;
        return HttpResponse.json(tokens());
    }),
    http.post('*/api/identity/auth/refresh', () => HttpResponse.json(tokens())),
    http.post('*/api/identity/auth/logout', () => new HttpResponse(null, { status: 204 })),
    http.get('*/api/identity/auth/me', () =>
        HttpResponse.json({ userId: accountId(currentEmail), email: currentEmail }),
    ),
    http.get('*/api/identity/users/me', () => HttpResponse.json(profile(currentEmail))),
    http.put('*/api/identity/users/me', async ({ request }) => {
        const { email: input } = (await request.json()) as { email?: string };
        const email = input?.trim().toLowerCase();
        if (email) {
            if (accounts.has(email)) return problem(409, 'Conflict', 'Email уже занят.');
            accounts.set(email, accountId(currentEmail));
            accounts.delete(currentEmail);
            const wallet = wallets.get(currentEmail);
            if (wallet) {
                wallets.set(email, wallet);
                wallets.delete(currentEmail);
            }
            currentEmail = email;
        }
        // В деморежиме вход принимает любой пароль, сам пароль не сохраняем.
        return new HttpResponse(null, { status: 204 });
    }),
    http.post('*/api/identity/users/:id/:action', ({ params }) => {
        if (accountId(currentEmail) !== adminId) return new HttpResponse(null, { status: 403 });
        const id = String(params.id);
        if (![...accounts.values()].includes(id)) return new HttpResponse(null, { status: 404 });
        if (params.action !== 'block' && params.action !== 'unblock')
            return new HttpResponse(null, { status: 404 });
        const block = params.action === 'block';
        if (blockedUsers.has(id) === block) return new HttpResponse(null, { status: 409 });
        if (block) blockedUsers.add(id);
        else blockedUsers.delete(id);
        return new HttpResponse(null, { status: 204 });
    }),
    http.get('*/api/identity/users/:id', ({ params }) => {
        if (accountId(currentEmail) !== adminId) return new HttpResponse(null, { status: 403 });
        const account = Array.from(accounts).find(([, id]) => id === params.id);
        return account
            ? HttpResponse.json(profile(account[0]))
            : new HttpResponse(null, { status: 404 });
    }),
];
