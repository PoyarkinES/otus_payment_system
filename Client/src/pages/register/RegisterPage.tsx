import { useNavigate } from 'react-router';
import { useState } from 'react';
import type { z } from 'zod';

import { login, register } from '@/shared/api/generated/identity/endpoints/auth/auth';
import { credentialsSchema as registerSchema } from '@/shared/auth/credentialsSchema';
import { useAuth } from '@/shared/auth/AuthContext';
import { AuthForm } from '@/shared/ui/AuthForm';
import type { AuthTokens } from '@/shared/api/generated/identity/model';

type RegisterFields = z.infer<typeof registerSchema>;

/** Страница регистрации — email + пароль, валидация, переход на главную после успеха. */
export function RegisterPage() {
    const { setTokens } = useAuth();
    const navigate = useNavigate();
    const [errors, setErrors] = useState<Partial<Record<keyof RegisterFields, string>>>({});
    const [requestError, setRequestError] = useState<unknown>(null);
    const [loading, setLoading] = useState(false);

    const handleSubmit = async (fields: RegisterFields) => {
        setRequestError(null);
        setErrors({});

        const result = registerSchema.safeParse(fields);
        if (!result.success) {
            const fieldErrors: Partial<Record<keyof RegisterFields, string>> = {};
            for (const err of result.error.issues) {
                const field = err.path[0] as keyof RegisterFields;
                if (field) {
                    fieldErrors[field] = err.message;
                }
            }
            setErrors(fieldErrors);
            return;
        }

        setLoading(true);
        try {
            // Регистрация создаёт аккаунт (201 + RegisterResult), но не возвращает токены.
            // Сразу после регистрации входим теми же данными для получения токенов.
            await register({ email: result.data.email, password: result.data.password });
            const loginResp = await login({
                email: result.data.email,
                password: result.data.password,
            });
            // apiFetch бросает на 4xx/5xx, поэтому при успехе data — AuthTokens.
            const tokens = loginResp.data as AuthTokens;
            setTokens(tokens);
            navigate('/wallets', { replace: true });
        } catch (err) {
            setRequestError(err);
        } finally {
            setLoading(false);
        }
    };

    return (
        <AuthForm
            mode="register"
            errors={errors}
            requestError={requestError}
            loading={loading}
            onSubmit={handleSubmit}
        />
    );
}
