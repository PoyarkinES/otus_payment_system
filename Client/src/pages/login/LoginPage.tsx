import { useLocation, useNavigate, type Path } from 'react-router';
import { useState } from 'react';
import { z } from 'zod';

import { login } from '@/shared/api/generated/identity/endpoints/auth/auth';
import { useAuth } from '@/shared/auth/AuthContext';
import { AuthForm } from '@/shared/ui/AuthForm';
import type { AuthTokens } from '@/shared/api/generated/identity/model';

const loginSchema = z.object({
    email: z.string().email('Некорректный формат email').max(320),
    password: z.string().min(1, 'Введите пароль'),
});

type LoginFields = z.infer<typeof loginSchema>;

/** Страница входа — email + пароль, валидация, переход на запрошенную страницу после успеха. */
export function LoginPage() {
    const { setTokens } = useAuth();
    const navigate = useNavigate();
    const location = useLocation();
    const [errors, setErrors] = useState<Partial<Record<keyof LoginFields, string>>>({});
    const [requestError, setRequestError] = useState<unknown>(null);
    const [loading, setLoading] = useState(false);

    // Восстанавливаем страницу, на которую пользователь хотел попасть до редиректа на login.
    const from = (location.state as { from?: Path } | null)?.from ?? '/wallets';

    const handleSubmit = async (fields: LoginFields) => {
        setRequestError(null);
        setErrors({});

        const result = loginSchema.safeParse(fields);
        if (!result.success) {
            const fieldErrors: Partial<Record<keyof LoginFields, string>> = {};
            for (const err of result.error.issues) {
                const field = err.path[0] as keyof LoginFields;
                if (field) {
                    fieldErrors[field] = err.message;
                }
            }
            setErrors(fieldErrors);
            return;
        }

        setLoading(true);
        try {
            const resp = await login({ email: result.data.email, password: result.data.password });
            // apiFetch бросает на 4xx/5xx, поэтому при успехе data — AuthTokens.
            const tokens = resp.data as AuthTokens;
            setTokens(tokens);
            navigate(from, { replace: true });
        } catch (err) {
            setRequestError(err);
        } finally {
            setLoading(false);
        }
    };

    return (
        <AuthForm
            mode="login"
            notice={
                location.state?.passwordChanged
                    ? 'Пароль изменён. Войдите с новым паролем.'
                    : undefined
            }
            errors={errors}
            requestError={requestError}
            loading={loading}
            onSubmit={handleSubmit}
        />
    );
}
