import { fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { clearTokens } from '@/shared/api/auth/storage';
import { renderRoute } from '@/shared/testing/render';
import { server } from '@/shared/testing/server';

const admin = '6defbbb1-6e91-43ce-8e76-15386daa8954';
const target = 'aae6414e-4e27-47e7-9c2e-369fadd474a3';
const path = '*/api/identity/users/' + target;

function profile(userId: string, status: string) {
    return {
        userId,
        status,
        email: userId === admin ? 'admin@example.test' : 'member@example.test',
        createdAt: '2026-11-01T09:00:00Z',
    };
}

beforeEach(() => {
    server.use(
        http.get('*/bff/me', () =>
            HttpResponse.json({ userId: admin, role: 'Admin', email: 'admin@example.test' }),
        ),
        http.get('*/api/identity/users/me', () => HttpResponse.json(profile(admin, 'Active'))),
    );
});
afterEach(clearTokens);

async function search(id: string) {
    renderRoute('/admin/users', true);
    fireEvent.change(await screen.findByLabelText('UUID пользователя'), { target: { value: id } });
    await userEvent.click(screen.getByRole('button', { name: 'Найти' }));
}

describe('Admin account status', () => {
    it('confirms the selected account before blocking or unblocking and reloads the current status', async () => {
        let status = 'Active';
        const actions: string[] = [];
        server.use(
            http.get(path, () => HttpResponse.json(profile(target, status))),
            http.post(path + '/block', () => {
                actions.push('block');
                status = 'Blocked';
                return new HttpResponse(null, { status: 204 });
            }),
            http.post(path + '/unblock', () => {
                actions.push('unblock');
                status = 'Active';
                return new HttpResponse(null, { status: 204 });
            }),
        );
        await search(target);
        await userEvent.click(await screen.findByRole('button', { name: 'Заблокировать' }));
        const first = within(await screen.findByRole('dialog'));
        expect(first.getByText(/member@example.test/)).toBeVisible();
        expect(first.getByText(target)).toBeVisible();
        await userEvent.click(first.getByRole('button', { name: 'Отмена' }));
        expect(actions).toEqual([]);
        for (const [action, final] of [
            ['Заблокировать', 'Заблокирован'],
            ['Разблокировать', 'Активен'],
        ]) {
            await userEvent.click(await screen.findByRole('button', { name: action }));
            const dialog = within(await screen.findByRole('dialog'));
            await userEvent.dblClick(dialog.getByRole('button', { name: action }));
            expect(await screen.findByText(final)).toBeVisible();
        }
        expect(actions).toEqual(['block', 'unblock']);
    });

    it('refreshes a stale result after a status conflict', async () => {
        let status = 'Active';
        server.use(
            http.get(path, () => HttpResponse.json(profile(target, status))),
            http.post(path + '/block', () => {
                status = 'Blocked';
                return HttpResponse.json(
                    { status: 409, detail: 'Пользователь уже заблокирован.' },
                    { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
                );
            }),
        );
        await search(target);
        await userEvent.click(await screen.findByRole('button', { name: 'Заблокировать' }));
        const editor = within(await screen.findByRole('dialog'));
        await userEvent.click(editor.getByRole('button', { name: 'Заблокировать' }));
        expect(await screen.findByText('Пользователь уже заблокирован.')).toBeVisible();
        expect(await screen.findByRole('button', { name: 'Разблокировать' })).toBeVisible();
        await userEvent.click(screen.getByRole('button', { name: 'Найти' }));
        expect(await screen.findByRole('button', { name: 'Разблокировать' })).toBeVisible();
        expect(screen.queryByText('Пользователь уже заблокирован.')).not.toBeInTheDocument();
        fireEvent.change(screen.getByLabelText('UUID пользователя'), { target: { value: '' } });
        expect(screen.queryByRole('button', { name: 'Разблокировать' })).not.toBeInTheDocument();
    });

    it('refreshes the same search if another admin has since changed the user', async () => {
        let status = 'Active';
        server.use(http.get(path, () => HttpResponse.json(profile(target, status))));
        await search(target);
        expect(await screen.findByRole('button', { name: 'Заблокировать' })).toBeVisible();
        status = 'Blocked';
        await userEvent.click(screen.getByRole('button', { name: 'Найти' }));
        expect(await screen.findByRole('button', { name: 'Разблокировать' })).toBeVisible();
    });

    it('does not offer to block the current administrator', async () => {
        server.use(
            http.get('*/api/identity/users/' + admin, () =>
                HttpResponse.json(profile(admin, 'Active')),
            ),
        );
        await search(admin.toUpperCase());
        expect(await screen.findByText('Это ваш аккаунт.')).toBeVisible();
        expect(screen.queryByRole('button', { name: 'Заблокировать' })).not.toBeInTheDocument();
    });

    it('does not offer an action when the returned user differs from the requested user', async () => {
        server.use(
            http.get(path, () =>
                HttpResponse.json(profile('f02f7cbc-c157-4807-a611-c5e91004a3fa', 'Active')),
            ),
        );
        await search(target);
        expect(await screen.findByText('Получен профиль другого пользователя.')).toBeVisible();
        expect(screen.queryByRole('button', { name: 'Заблокировать' })).not.toBeInTheDocument();
    });
});
