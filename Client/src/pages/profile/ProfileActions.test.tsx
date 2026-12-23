import { fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { clearTokens, getSnapshot } from '@/shared/api/auth/storage';
import { renderRoute } from '@/shared/testing/render';
import { server } from '@/shared/testing/server';

const profileUrl = '*/api/identity/users/me';
const account = {
    userId: '01234567-aaaa-4eee-bccc-0123456789ab',
    email: 'old@example.com',
    status: 'Active',
    createdAt: '2026-11-01T10:00:00Z',
};

beforeEach(() => {
    server.use(
        http.get('*/bff/me', () =>
            HttpResponse.json({ userId: account.userId, email: account.email, role: 'User' }),
        ),
        http.get(profileUrl, () => HttpResponse.json(account)),
    );
});
afterEach(clearTokens);

async function edit(action: string) {
    renderRoute('/profile', true);
    await userEvent.click(await screen.findByRole('button', { name: action }));
    return within(await screen.findByRole('dialog'));
}

describe('Profile actions', () => {
    it('sends only the email and displays the saved address even while the access token has old claims', async () => {
        const requests: unknown[] = [];
        server.use(
            http.put(profileUrl, async ({ request }) => {
                requests.push(await request.json());
                return new HttpResponse(null, { status: 204 });
            }),
            http.get(profileUrl, () =>
                HttpResponse.json({
                    ...account,
                    email: requests.length ? 'new@example.com' : account.email,
                }),
            ),
        );
        const editor = await edit('Изменить email');
        const field = editor.getByLabelText('Новый email');
        fireEvent.change(field, { target: { value: ' OLD@EXAMPLE.COM ' } });
        expect(editor.getByRole('button', { name: 'Сохранить' })).toBeDisabled();
        fireEvent.change(field, { target: { value: 'bad' } });
        expect(editor.getByRole('button', { name: 'Сохранить' })).toBeDisabled();
        fireEvent.change(field, { target: { value: ' New@Example.com ' } });
        await userEvent.click(editor.getByRole('button', { name: 'Сохранить' }));
        expect(await screen.findByText('new@example.com')).toBeVisible();
        expect(requests).toEqual([{ email: 'new@example.com' }]);
        expect(getSnapshot().accessToken).toBe('fake-at');
        await userEvent.click(screen.getByRole('link', { name: 'Кошельки' }));
        await userEvent.click(screen.getByRole('link', { name: 'Профиль' }));
        expect(await screen.findByText('new@example.com')).toBeVisible();
    });

    it('keeps an email conflict editable and leaves the original address on cancel', async () => {
        server.use(
            http.put(profileUrl, () =>
                HttpResponse.json(
                    { status: 409, detail: 'Email уже занят.' },
                    { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
                ),
            ),
        );
        const editor = await edit('Изменить email');
        const field = editor.getByLabelText('Новый email');
        fireEvent.change(field, { target: { value: 'taken@example.com' } });
        await userEvent.click(editor.getByRole('button', { name: 'Сохранить' }));
        expect(await editor.findByText('Email уже занят.')).toBeVisible();
        expect(field).toHaveValue('taken@example.com');
        await userEvent.click(editor.getByRole('button', { name: 'Отмена' }));
        expect(screen.getByText(account.email)).toBeVisible();
        expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    });

    it('validates a matching password, submits it alone and returns to login with a cleared session', async () => {
        const calls: unknown[] = [];
        server.use(
            http.put(profileUrl, async ({ request }) => {
                calls.push(await request.json());
                return new HttpResponse(null, { status: 204 });
            }),
        );
        const editor = await edit('Сменить пароль');
        const first = editor.getByLabelText('Новый пароль');
        const second = editor.getByLabelText('Повторите пароль');
        const submit = editor.getByRole('button', { name: 'Сохранить' });
        expect(first).toHaveAttribute('type', 'password');
        expect(second).toHaveAttribute('type', 'password');
        for (const password of ['test1', 'abcdefgh', '12345678', 'a1' + 'x'.repeat(127)]) {
            fireEvent.change(first, { target: { value: password } });
            fireEvent.change(second, { target: { value: password } });
            expect(submit).toBeDisabled();
        }
        fireEvent.change(first, { target: { value: 'ValidPass123' } });
        expect(submit).toBeDisabled();
        expect(editor.getByText('Пароли не совпадают.')).toBeVisible();
        fireEvent.change(second, { target: { value: 'ValidPass123' } });
        await userEvent.click(submit);
        expect(await screen.findByRole('heading', { name: 'Вход' })).toBeVisible();
        expect(screen.getByText(/Пароль изменён/)).toBeVisible();
        expect(calls).toEqual([{ password: 'ValidPass123' }]);
        expect(getSnapshot()).toMatchObject({ accessToken: null, refreshToken: null });
        expect(screen.getByLabelText('Пароль')).toHaveValue('');
    });

    it('keeps the session and shows the server field error if a password is rejected', async () => {
        server.use(
            http.put(profileUrl, () =>
                HttpResponse.json(
                    { status: 400, errors: { password: ['Пароль отклонён.'] } },
                    { status: 400, headers: { 'Content-Type': 'application/problem+json' } },
                ),
            ),
        );
        const editor = await edit('Сменить пароль');
        for (const label of ['Новый пароль', 'Повторите пароль'])
            fireEvent.change(editor.getByLabelText(label), { target: { value: 'TestPass1' } });
        await userEvent.click(editor.getByRole('button', { name: 'Сохранить' }));
        expect(await editor.findByText('Пароль отклонён.')).toBeVisible();
        expect(editor.getByText(/Код для поддержки:/)).toBeVisible();
        expect(getSnapshot().refreshToken).toBe('fake-rt');
    });
});
