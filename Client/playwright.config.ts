import { defineConfig } from '@playwright/test';

const baseURL = 'http://localhost:5173';
const port = Number(process.env.E2E_GATEWAY_PORT ?? 8080);
const gateway = 'http://127.0.0.1:' + port;

export default defineConfig({
    testDir: './e2e',
    testMatch: '**/*.e2e.ts',
    forbidOnly: !!process.env.CI,
    workers: 1,
    timeout: 60_000,
    expect: { timeout: 15_000 },
    use: { baseURL: gateway, browserName: 'chromium', locale: 'ru-RU' },
    webServer: {
        command: 'npm run dev -- --host localhost',
        url: baseURL,
        env: { VITE_API_BASE_URL: gateway, VITE_API_MOCKS: 'false' },
    },
});
