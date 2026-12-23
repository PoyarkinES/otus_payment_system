import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router';

import { clearTokens, getSnapshot } from '@/shared/api/auth/storage';
import {
    getGetMyProfileQueryKey,
    type getMyProfileResponse,
    updateMyProfile,
} from '@/shared/api/generated/identity/endpoints/users/users';
import { isApiProblem } from '@/shared/api/problem';
import { credentialsSchema } from '@/shared/auth/credentialsSchema';
import { ErrorState, SupportCode } from '@/shared/ui/ErrorState';

type Field = 'email' | 'password';

export function ProfileActions({ currentEmail }: { currentEmail: string }) {
    const [field, setField] = useState<Field | null>(null);
    const [saved, setSaved] = useState(false);
    return (
        <div className="grid gap-3">
            <div className="grid gap-3 sm:flex sm:flex-wrap">
                <Button variant="outlined" sx={{ minHeight: 44 }} onClick={() => setField('email')}>
                    Изменить email
                </Button>
                <Button
                    variant="outlined"
                    sx={{ minHeight: 44 }}
                    onClick={() => setField('password')}
                >
                    Сменить пароль
                </Button>
            </div>
            {saved && (
                <Alert role="status" severity="success" onClose={() => setSaved(false)}>
                    Email изменён.
                </Alert>
            )}
            {field && (
                <EditDialog
                    field={field}
                    currentEmail={currentEmail}
                    close={() => setField(null)}
                    onSaved={() => {
                        setField(null);
                        setSaved(true);
                    }}
                />
            )}
        </div>
    );
}

type EditDialogProps = {
    field: Field;
    currentEmail: string;
    close: () => void;
    onSaved: () => void;
};

function EditDialog({ field, currentEmail, close, onSaved }: EditDialogProps) {
    const password = field === 'password';
    const [input, setInput] = useState('');
    const [repeat, setRepeat] = useState('');
    const [pending, setPending] = useState(false);
    const [error, setError] = useState<unknown>(null);
    const lock = useRef(false);
    const client = useQueryClient();
    const navigate = useNavigate();
    const value = password ? input : input.trim().toLowerCase();
    const validation = credentialsSchema.shape[field].safeParse(value);
    const unchanged = !password && value === currentEmail.toLowerCase();
    const mismatch = password && input !== repeat;
    const fieldError = isApiProblem(error) ? error.errors[field]?.[0] : undefined;
    const hint =
        fieldError ||
        (input && (unchanged ? 'Это ваш текущий email.' : validation.error?.issues[0]?.message));
    const valid = validation.success && !unchanged && !mismatch;

    async function save(event: FormEvent) {
        event.preventDefault();
        if (!valid || lock.current) return;
        lock.current = true;
        setPending(true);
        setError(null);
        const { sessionId } = getSnapshot();
        try {
            // Отправляем пароль напрямую, чтобы не сохранять его в кеше мутаций.
            await updateMyProfile(password ? { password: value } : { email: value });
            if (getSnapshot().sessionId !== sessionId) return;
            if (password) {
                // Identity уже отозвал refresh-токены. Дополнительный logout не нужен.
                try {
                    await navigate('/login', {
                        replace: true,
                        flushSync: true,
                        state: { passwordChanged: true },
                    });
                } finally {
                    if (getSnapshot().sessionId === sessionId) clearTokens();
                }
            } else {
                client.setQueryData<getMyProfileResponse>(getGetMyProfileQueryKey(), (previous) =>
                    previous?.status === 200
                        ? { ...previous, data: { ...previous.data, email: value } }
                        : previous,
                );
                onSaved();
            }
        } catch (reason) {
            setError(reason);
            lock.current = false;
            setPending(false);
        }
    }

    return (
        <Dialog
            open
            fullWidth
            maxWidth="xs"
            aria-labelledby="edit-title"
            onClose={pending ? undefined : close}
        >
            <form noValidate onSubmit={save}>
                <DialogTitle id="edit-title">
                    {password ? 'Сменить пароль' : 'Изменить email'}
                </DialogTitle>
                <DialogContent>
                    <div className="grid min-w-0 gap-5 pt-1">
                        <Typography color="text.secondary" className="wrap-anywhere">
                            {password
                                ? 'После смены пароля потребуется снова войти в аккаунт.'
                                : 'Текущий email — ' + currentEmail}
                        </Typography>
                        <TextField
                            autoFocus
                            fullWidth
                            name={field}
                            label={password ? 'Новый пароль' : 'Новый email'}
                            type={password ? 'password' : 'email'}
                            autoComplete={password ? 'new-password' : 'email'}
                            disabled={pending}
                            value={input}
                            onChange={(event) => {
                                setInput(event.target.value);
                                setError(null);
                            }}
                            error={Boolean(hint)}
                            helperText={
                                hint ||
                                (password
                                    ? 'От 8 до 128 символов, хотя бы одна латинская буква и одна цифра.'
                                    : 'Используйте новый адрес при следующем входе.')
                            }
                        />
                        {password && (
                            <TextField
                                fullWidth
                                type="password"
                                autoComplete="new-password"
                                label="Повторите пароль"
                                disabled={pending}
                                value={repeat}
                                onChange={(event) => setRepeat(event.target.value)}
                                error={Boolean(repeat && mismatch)}
                                helperText={repeat && mismatch ? 'Пароли не совпадают.' : undefined}
                            />
                        )}
                        {error !== null && !fieldError && <ErrorState error={error} />}
                        {fieldError && isApiProblem(error) && error.traceId && (
                            <SupportCode id={error.traceId} />
                        )}
                    </div>
                </DialogContent>
                <DialogActions sx={{ px: 3, pb: 3, pt: 0 }}>
                    <Button disabled={pending} onClick={close}>
                        Отмена
                    </Button>
                    <Button
                        type="submit"
                        variant="contained"
                        disableElevation
                        disabled={!valid || pending}
                    >
                        {pending ? 'Сохраняем…' : 'Сохранить'}
                    </Button>
                </DialogActions>
            </form>
        </Dialog>
    );
}
