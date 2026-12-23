import { act, fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { clearTokens } from '@/shared/api/auth/storage';
import type { BffTransferResult } from '@/shared/api/generated/model';
import { renderRoute } from '@/shared/testing/render';
import { server } from '@/shared/testing/server';

const sender = '00000000-0000-4000-8000-000000000001';
const recipient = 'cb68e9e9-8297-4ab8-82ef-36c604e2c658';
const wallet = {
    id: '00000000-0000-4000-8000-000000000002',
    currency: 'RUB',
    status: 'Active',
    available: 500,
    held: 0,
    total: 500,
    recentOperations: [],
};
const transfer: BffTransferResult = {
    id: '2b94ff18-3ec6-475f-8473-894dd6b40be0',
    fromUserId: sender,
    toUserId: recipient,
    currency: 'RUB',
    amount: 125.1234,
    status: 'Completed',
    createdAt: '2026-12-19T13:45:00Z',
    completedAt: '2026-12-19T13:45:02Z',
};
const detail = '*/api/transfers/' + transfer.id;

function accepted() {
    return HttpResponse.json(
        { transferId: transfer.id, status: 'Created' },
        { status: 202, headers: { 'Content-Type': 'application/problem+json; charset=utf-8' } },
    );
}

beforeEach(() => {
    server.use(
        http.get('*/bff/me', () =>
            HttpResponse.json({ userId: sender, role: 'User', email: 'a@test.local' }),
        ),
        http.get('*/bff/wallets', () => HttpResponse.json({ wallets: [wallet], totals: [] })),
        http.get('*/bff/transfers', () => HttpResponse.json({ transfers: [] })),
    );
});
afterEach(() => {
    clearTokens();
    localStorage.clear();
    vi.restoreAllMocks();
});

async function review() {
    const user = userEvent.setup();
    const to = await screen.findByRole('textbox', { name: 'UUID получателя' });
    await user.type(to, recipient);
    await user.type(screen.getByLabelText('Сумма перевода'), '125,1234');
    await user.click(screen.getByRole('button', { name: 'Продолжить' }));
    return user;
}

describe('Transfers', () => {
    it('never offers to repeat or save an incoming transfer', async () => {
        server.use(
            http.get(detail, () =>
                HttpResponse.json({ ...transfer, fromUserId: recipient, toUserId: sender }),
            ),
        );
        renderRoute('/transfers/' + transfer.id, true);
        expect(await screen.findByRole('link', { name: 'Новый перевод' })).toBeVisible();
        expect(screen.queryByRole('link', { name: 'Повторить перевод' })).not.toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'В избранное' })).not.toBeInTheDocument();
    });

    it('only prefills the recipient when the previous amount is hidden', async () => {
        server.use(http.get(detail, () => HttpResponse.json(transfer)));
        renderRoute('/transfers/' + transfer.id, true);
        await userEvent.click(await screen.findByRole('button', { name: 'Скрыть суммы' }));
        await userEvent.click(await screen.findByRole('link', { name: 'Повторить перевод' }));
        expect(await screen.findByLabelText('UUID получателя')).toHaveValue(recipient);
        expect(screen.getByLabelText('Сумма перевода')).toHaveValue('');
        expect(screen.getByText('Суммы скрыты. Введите сумму нового перевода.')).toBeVisible();
        expect(screen.getByRole('button', { name: 'Продолжить' })).toBeDisabled();
    });

    it('repeats a completed transfer from history only after review, using a fresh key', async () => {
        const keys: (string | null)[] = [];
        const sent: unknown[] = [];
        server.use(
            http.get(detail, () => HttpResponse.json(transfer)),
            http.get('*/bff/transfers', () =>
                HttpResponse.json({ transfers: keys.length ? [transfer] : [] }),
            ),
            http.post('*/api/transfers', async ({ request }) => {
                keys.push(request.headers.get('Idempotency-Key'));
                sent.push(await request.json());
                return accepted();
            }),
        );
        renderRoute('/transfers', true);
        const user = await review();
        await user.click(screen.getByRole('button', { name: 'Подтвердить перевод' }));
        await user.click(await screen.findByRole('link', { name: 'Новый перевод' }));
        await user.click(await screen.findByRole('link', { name: /Перевод выполнен/ }));
        await user.click(await screen.findByRole('link', { name: 'Повторить перевод' }));
        expect(await screen.findByLabelText('UUID получателя')).toHaveValue(recipient);
        const amount = screen.getByLabelText('Сумма перевода');
        expect(amount).toHaveValue('125,1234');
        fireEvent.change(amount, { target: { value: '501' } });
        expect(screen.getByRole('button', { name: 'Продолжить' })).toBeDisabled();
        fireEvent.change(amount, { target: { value: '12,01' } });
        await user.click(screen.getByRole('button', { name: 'Продолжить' }));
        expect(keys).toHaveLength(1);
        await user.click(screen.getByRole('button', { name: 'Подтвердить перевод' }));
        expect(await screen.findByRole('heading', { name: 'Перевод выполнен' })).toBeVisible();
        expect(keys).toHaveLength(2);
        expect(keys[1]).toBeTruthy();
        expect(keys[1]).not.toBe(keys[0]);
        expect(sent[1]).toEqual({ toUserId: recipient, amount: 12.01, currency: 'RUB' });
    });

    it('saves a named recipient locally, scopes favorites by sender and allows removal', async () => {
        server.use(http.get(detail, () => HttpResponse.json(transfer)));
        const user = userEvent.setup();
        const page = renderRoute('/transfers/' + transfer.id, true);
        await user.click(
            await screen.findByRole('button', { name: 'Скопировать UUID получателя' }),
        );
        expect(await navigator.clipboard.readText()).toBe(recipient);
        await user.click(await screen.findByRole('button', { name: 'В избранное' }));
        await user.type(screen.getByLabelText('Имя в избранном'), 'Саша');
        await user.click(screen.getByRole('button', { name: 'Сохранить' }));
        expect(await screen.findByRole('button', { name: 'Убрать из избранного' })).toBeVisible();
        page.unmount();
        server.use(
            http.get(
                '*/bff/me',
                () => HttpResponse.json({ userId: recipient, role: 'User', email: 'b@test.local' }),
                { once: true },
            ),
        );
        const other = renderRoute('/transfers', true);
        await screen.findByLabelText('UUID получателя');
        expect(
            screen.queryByRole('button', { name: 'Избранные получатели' }),
        ).not.toBeInTheDocument();
        other.unmount();
        renderRoute('/transfers', true);
        await user.click(await screen.findByRole('button', { name: 'Избранные получатели' }));
        const dialog = within(screen.getByRole('dialog'));
        const saved = dialog.getByRole('button', { name: /^Саша/ });
        expect(saved).toHaveTextContent(recipient);
        await user.click(saved);
        expect(screen.getByLabelText('UUID получателя')).toHaveValue(recipient);
        expect(screen.getByLabelText('Сумма перевода')).toHaveValue('');
        await user.click(screen.getByRole('button', { name: 'Избранные получатели' }));
        await user.click(screen.getByRole('button', { name: 'Удалить Саша из избранного' }));
        expect(
            screen.queryByRole('button', { name: 'Избранные получатели' }),
        ).not.toBeInTheDocument();
        expect(screen.getByLabelText('UUID получателя')).toHaveValue(recipient);
    });

    it('keeps new transfers available when saving favorites fails', async () => {
        server.use(http.get(detail, () => HttpResponse.json(transfer)));
        const user = userEvent.setup();
        renderRoute('/transfers/' + transfer.id, true);
        await user.click(await screen.findByRole('button', { name: 'В избранное' }));
        await user.type(screen.getByLabelText('Имя в избранном'), 'Саша');
        vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
            throw new Error();
        });
        await user.click(screen.getByRole('button', { name: 'Сохранить' }));
        expect(await screen.findByText(/Не удалось сохранить избранное/)).toBeVisible();
        await user.click(screen.getByRole('button', { name: 'Отмена' }));
        await user.click(screen.getByRole('link', { name: 'Новый перевод' }));
        expect(await screen.findByLabelText('UUID получателя')).toHaveValue('');
    });

    it('carries a wallet amount into the transfer without submitting it', async () => {
        renderRoute('/wallets', true);
        const input = await screen.findByRole('spinbutton', { name: 'Сумма операции' });
        fireEvent.change(input, { target: { value: '45.61' } });
        await userEvent.click(screen.getByRole('link', { name: 'Перевести' }));
        expect(await screen.findByLabelText('Сумма перевода')).toHaveValue('45.61');
        expect(screen.getByRole('button', { name: 'Продолжить' })).toBeDisabled();
    });

    it.each([
        [404, 'RecipientNotFound', 'Получатель не найден или недоступен.'],
        [503, 'RecipientValidationUnavailable', 'Сервис проверки получателя недоступен.'],
    ])(
        'allows a new intent after a definitive %s rejection',
        async (status, code, detailMessage) => {
            const keys: (string | null)[] = [];
            server.use(
                http.post('*/api/transfers', ({ request }) => {
                    keys.push(request.headers.get('Idempotency-Key'));
                    return keys.length === 1
                        ? HttpResponse.json(
                              { status, code, detail: detailMessage },
                              {
                                  status,
                                  headers: { 'Content-Type': 'application/problem+json' },
                              },
                          )
                        : accepted();
                }),
                http.get(detail, () => HttpResponse.json(transfer)),
            );
            renderRoute('/transfers', true);
            const user = await review();
            await user.click(screen.getByRole('button', { name: 'Подтвердить перевод' }));
            expect(await screen.findByText(detailMessage)).toBeVisible();
            await user.click(screen.getByRole('button', { name: 'Изменить' }));
            await user.click(screen.getByRole('button', { name: 'Продолжить' }));
            await user.click(screen.getByRole('button', { name: 'Подтвердить перевод' }));
            expect(await screen.findByText('Перевод выполнен')).toBeVisible();
            expect(keys).toHaveLength(2);
            expect(keys[1]).not.toBe(keys[0]);
        },
    );

    it('sends one confirmed transfer through Gateway and polls until completion', async () => {
        const requests: { body: unknown; key: string | null; auth: string | null }[] = [];
        let checks = 0;
        server.use(
            http.post('*/api/transfers', async ({ request }) => {
                requests.push({
                    body: await request.json(),
                    key: request.headers.get('Idempotency-Key'),
                    auth: request.headers.get('Authorization'),
                });
                return accepted();
            }),
            http.get(detail, () => {
                checks++;
                return HttpResponse.json(
                    checks === 1 ? { ...transfer, status: 'Held', completedAt: null } : transfer,
                );
            }),
            http.get('*/bff/transfers', () =>
                HttpResponse.json({ transfers: checks > 1 ? [transfer] : [] }),
            ),
        );
        renderRoute('/wallets', true);
        await userEvent.click(await screen.findByRole('link', { name: 'Перевести' }));
        await review();
        expect(screen.getByText(recipient)).toBeVisible();
        expect(screen.getByText('125,1234 ₽')).toBeVisible();
        expect(requests).toHaveLength(0);
        const confirm = screen.getByRole('button', { name: 'Подтвердить перевод' });
        // Второй клик приходит до того, как React успевает отключить кнопку.
        act(() => {
            confirm.click();
            confirm.click();
        });
        expect(await screen.findByText('Средства зарезервированы')).toBeVisible();
        expect(await screen.findByText('Перевод выполнен', {}, { timeout: 4000 })).toBeVisible();
        expect(requests).toEqual([
            {
                body: { toUserId: recipient, amount: 125.1234, currency: 'RUB' },
                key: expect.stringMatching(/^[\da-f-]{36}$/i),
                auth: 'Bearer fake-at',
            },
        ]);
        const history = within(screen.getByRole('region', { name: 'Исходящие переводы' }));
        expect(await history.findByText(recipient)).toBeVisible();
        expect(checks).toBe(2);
    });

    it('resubmits the same intent with the same key after a lost response', async () => {
        const keys: (string | null)[] = [];
        server.use(
            http.post('*/api/transfers', ({ request }) => {
                keys.push(request.headers.get('Idempotency-Key'));
                return keys.length === 1 ? HttpResponse.error() : accepted();
            }),
            http.get(detail, () => HttpResponse.json(transfer)),
        );
        renderRoute('/transfers', true);
        const user = await review();
        await user.click(screen.getByRole('button', { name: 'Подтвердить перевод' }));
        await user.click(await screen.findByRole('button', { name: 'Повторить запрос' }));
        expect(await screen.findByText('Перевод выполнен')).toBeVisible();
        expect(keys[0]).toBeTruthy();
        expect(keys).toEqual([keys[0], keys[0]]);
    });

    it('checks recipient, precision and available funds before review, and allows corrections', async () => {
        renderRoute('/transfers', true);
        const to = await screen.findByRole('textbox', { name: 'UUID получателя' });
        const amount = screen.getByLabelText('Сумма перевода');
        const next = screen.getByRole('button', { name: 'Продолжить' });
        const change = (field: HTMLElement, value: string) =>
            fireEvent.change(field, { target: { value } });
        change(amount, '50');
        for (const id of ['bad', sender.toUpperCase(), '00000000-0000-0000-0000-000000000000']) {
            change(to, id);
            expect(next).toBeDisabled();
        }
        change(to, recipient);
        for (const value of ['0', '-1', '1e2', '1.12345', '500.01']) {
            change(amount, value);
            expect(next).toBeDisabled();
        }
        expect(screen.getByText(/Недостаточно средств/)).toBeVisible();
        change(amount, '500');
        await userEvent.click(next);
        await userEvent.click(screen.getByRole('button', { name: 'Изменить' }));
        expect(screen.getByLabelText('Сумма перевода')).toHaveValue('500');
    });

    it('opens a confirming transfer from history, explains uncertainty and only rechecks its status', async () => {
        const confirming = { ...transfer, status: 'Confirming', completedAt: null };
        let checks = 0;
        server.use(
            http.get('*/bff/transfers', () => HttpResponse.json({ transfers: [confirming] })),
            http.get(detail, () => HttpResponse.json(++checks === 1 ? confirming : transfer)),
        );
        renderRoute('/transfers', true);
        const row = await screen.findByRole('link', { name: /Уточняем результат/ });
        expect(row).toHaveTextContent('125,1234 ₽');
        await userEvent.click(screen.getByRole('button', { name: 'Скрыть суммы' }));
        expect(row).not.toHaveTextContent('125,1234');
        await userEvent.click(row);
        expect(await screen.findByText(/не отправляйте перевод повторно/i)).toBeVisible();
        expect(screen.queryByRole('link', { name: 'Повторить перевод' })).not.toBeInTheDocument();
        expect(
            screen.queryByRole('button', { name: 'Подтвердить перевод' }),
        ).not.toBeInTheDocument();
        expect(await screen.findByText('Перевод выполнен', {}, { timeout: 4000 })).toBeVisible();
        expect(screen.queryByText(/125,1234/)).not.toBeInTheDocument();
    });

    it.each([
        ['FraudBlocked', /проверку безопасности/i],
        ['FallbackBlocked', /проверку безопасности/i],
        ['WalletHoldRejected', /доступный остаток/i],
    ])('explains %s on a rejected transfer', async (failureCode, reason) => {
        server.use(
            http.get(detail, () =>
                HttpResponse.json({
                    ...transfer,
                    status: 'Failed',
                    failureCode,
                    failureMessage: 'Wallets вернул 409.',
                    completedAt: null,
                }),
            ),
        );
        renderRoute('/transfers/' + transfer.id, true);
        expect(await screen.findByText(reason)).toBeVisible();
        expect(screen.getByText('Перевод отклонён')).toBeVisible();
        expect(screen.queryByRole('link', { name: 'Повторить перевод' })).not.toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'В избранное' })).not.toBeInTheDocument();
    });

    it('retries a status lookup without asking to send money again', async () => {
        server.use(
            http.get(detail, () => HttpResponse.error(), { once: true }),
            http.get(detail, () => HttpResponse.json(transfer)),
        );
        renderRoute('/transfers/' + transfer.id, true);
        await userEvent.click(await screen.findByRole('button', { name: 'Повторить' }));
        expect(await screen.findByText('Перевод выполнен')).toBeVisible();
    });

    it('shows outgoing history even without an active wallet', async () => {
        server.use(
            http.get('*/bff/wallets', () =>
                HttpResponse.json({ wallets: [{ ...wallet, status: 'Frozen' }], totals: [] }),
            ),
        );
        renderRoute('/transfers', true);
        expect(await screen.findByText(/Переводы доступны только/)).toBeVisible();
        expect(screen.getByText('Исходящих переводов пока нет')).toBeVisible();
        expect(screen.queryByLabelText('Сумма перевода')).not.toBeInTheDocument();
    });
});
