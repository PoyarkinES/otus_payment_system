import { randomUUID } from 'node:crypto';
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

async function checkAccessibility(page: Page) {
    const report = await new AxeBuilder({ page })
        .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
        .analyze();
    // axe открывает временную вкладку при сборке отчёта.
    await page.bringToFront();
    expect
        .soft(
            report.violations.map(({ id, nodes }) => ({
                id,
                elements: nodes.map((node) => [node.target, node.failureSummary]),
            })),
            new URL(page.url()).pathname,
        )
        .toEqual([]);
}

async function register(request: APIRequestContext) {
    const email = 'smoke-' + randomUUID() + '@otus.test';
    const password = randomUUID() + 'A9!';
    const response = await request.post('/api/identity/auth/register', {
        data: { email, password },
    });
    expect(response.status()).toBe(201);
    const { userId } = await response.json();
    expect(userId).toBeTruthy();
    return { email, password, userId };
}

test('перевод через Gateway отражается в истории и на обоих кошельках', async ({
    page,
    request,
}) => {
    const sender = await register(request);
    const recipient = await register(request);
    const button = (name: string) => page.getByRole('button', { name, exact: true });
    const link = (name: string) => page.getByRole('link', { name, exact: true });
    const login = async (account: typeof sender) => {
        await page.goto('http://localhost:5173/login');
        await expect(button('Войти')).toBeVisible();
        if (account === sender) await checkAccessibility(page);
        await page.getByLabel('Email', { exact: true }).fill(account.email);
        await page.getByLabel('Пароль', { exact: true }).fill(account.password);
        await button('Войти').click();
        await expect(page.getByRole('heading', { name: 'Кошельки' })).toBeVisible();
    };

    await login(sender);
    await button('Создать кошелёк').click();
    await page.getByLabel('Сумма операции').fill('400');
    await button('Пополнить').click();
    await expect(page.getByText('400,00 ₽', { exact: true })).toBeVisible();
    await checkAccessibility(page);

    const requests: string[] = [];
    page.on('request', (request) => {
        if (request.method() === 'POST' && new URL(request.url()).pathname === '/api/transfers') {
            requests.push(request.headers()['idempotency-key']);
        }
    });
    await link('Перевести').click();
    await page.getByLabel('UUID получателя', { exact: true }).fill(recipient.userId);
    await page.getByLabel('Сумма перевода').fill('150,25');
    await expect(button('Продолжить')).toBeEnabled();
    // Проверяем контраст, когда кнопка закончила переход из отключённого состояния.
    await expect
        .poll(() => button('Продолжить').evaluate((el) => el.getAnimations().length))
        .toBe(0);
    await checkAccessibility(page);
    await button('Продолжить').click();
    await expect(page.getByText(recipient.userId, { exact: true })).toBeVisible();
    expect(requests).toHaveLength(0);
    await button('Подтвердить перевод').click();
    await expect(page.getByRole('heading', { name: 'Перевод выполнен' })).toBeVisible();
    expect(requests).toEqual([expect.stringMatching(/^[\da-f-]{36}$/i)]);

    await link('Кошельки').click();
    await expect(page.getByText('249,75 ₽', { exact: true })).toBeVisible();
    await link('Операции').click();
    // Такая же операция есть в кратком списке, пока роутер ещё показывает кошелёк.
    const history = page.getByRole('region', { name: 'Рублёвый кошелёк' });
    const row = history.getByRole('button', { name: /Исходящий перевод/ });
    await expect(row).toHaveText(/−150,25/);
    await row.press('Enter');
    const details = page.getByRole('dialog', { name: 'Детали операции' });
    await expect(details).toContainText('249,75 ₽');
    // MUI меняет прозрачность контейнера. Проверяем контраст после завершения анимации.
    await expect(details.locator('..')).toHaveCSS('opacity', '1');
    await checkAccessibility(page);
    await page.keyboard.press('Escape');
    await expect(details).toBeHidden();
    await expect(row).toBeFocused();

    await link('Профиль').click();
    await button('Выйти').click();
    await expect(page.getByRole('heading', { name: 'Вход' })).toBeVisible();
    await login(recipient);
    await expect(page.getByText('150,25 ₽', { exact: true })).toBeVisible();
});
