import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Paper from '@mui/material/Paper';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useRef, useState, type FormEvent } from 'react';
import { useOutletContext } from 'react-router';
import { z } from 'zod';

import { ProfileDetails } from '@/pages/profile/ProfileDetails';
import {
    useBlockUser,
    useGetUserById,
    useUnblockUser,
} from '@/shared/api/generated/identity/endpoints/users/users';
import { ErrorState } from '@/shared/ui/ErrorState';
import { LoadingState } from '@/shared/ui/LoadingState';

const userIdSchema = z.guid();

export function AdminUserPage() {
    const [input, setInput] = useState('');
    const [lookup, setLookup] = useState<{ id: string; attempt: number } | null>(null);
    const [invalid, setInvalid] = useState(false);

    function search(event: FormEvent) {
        event.preventDefault();
        const id = input.trim().toLowerCase();
        if (!userIdSchema.safeParse(id).success) {
            setInvalid(true);
            return;
        }
        // Повторный поиск того же UUID тоже обновляет профиль и сбрасывает прошлые сообщения.
        setLookup((previous) => ({ id, attempt: (previous?.attempt ?? 0) + 1 }));
    }

    return (
        <section className="flex flex-col gap-4">
            <Typography variant="h4" component="h1">
                Поиск пользователя
            </Typography>
            <Paper
                component="form"
                variant="outlined"
                className="grid gap-4 p-5 sm:grid-cols-[minmax(0,1fr)_auto] sm:items-start"
                onSubmit={search}
            >
                <TextField
                    label="UUID пользователя"
                    value={input}
                    onChange={(event) => {
                        setInput(event.target.value);
                        setInvalid(false);
                        setLookup(null);
                    }}
                    error={invalid}
                    helperText={
                        invalid && 'Введите UUID в формате xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx.'
                    }
                    fullWidth
                />
                <Button
                    type="submit"
                    variant="contained"
                    disableElevation
                    sx={{ minHeight: 48, px: 4, mt: { sm: 0.5 } }}
                >
                    Найти
                </Button>
            </Paper>
            {lookup && <UserResult key={lookup.attempt} id={lookup.id} />}
        </section>
    );
}

function UserResult({ id }: { id: string }) {
    const adminId = useOutletContext<string>();
    const result = useGetUserById(id);
    const block = useBlockUser();
    const unblock = useUnblockUser();
    const [confirm, setConfirm] = useState(false);
    const lock = useRef(false);
    const pending = block.isPending || unblock.isPending;

    if (result.isFetching) return <LoadingState label="Загружаем пользователя…" />;
    if (result.error || result.data?.status !== 200)
        return <ErrorState error={result.error} onRetry={() => result.refetch()} />;

    const user = result.data.data;
    if (user.userId.toLowerCase() !== id)
        return <Alert severity="error">Получен профиль другого пользователя.</Alert>;

    const self = id === adminId.toLowerCase();
    const active = user.status === 'Active';
    const action = active ? 'Заблокировать' : 'Разблокировать';
    const canChange = !self && (active || user.status === 'Blocked');

    function changeStatus() {
        if (!canChange || lock.current) return;
        lock.current = true;
        block.reset();
        unblock.reset();
        const mutation = active ? block : unblock;
        mutation.mutate(
            { id },
            {
                onSettled: async () => {
                    setConfirm(false);
                    // Статус мог измениться у другого администратора даже при 409.
                    await result.refetch();
                    lock.current = false;
                },
            },
        );
    }

    return (
        <>
            <ProfileDetails email={user.email} status={user.status} userId={user.userId} />
            {self && <Typography color="text.secondary">Это ваш аккаунт.</Typography>}
            {(block.error || unblock.error) && <ErrorState error={block.error ?? unblock.error} />}
            {(block.isSuccess || unblock.isSuccess) && (
                <Alert severity="success" role="status">
                    Статус аккаунта обновлён.
                </Alert>
            )}
            {canChange && (
                <div>
                    <Button
                        variant="outlined"
                        color={active ? 'error' : 'primary'}
                        sx={{ minHeight: 44 }}
                        onClick={() => setConfirm(true)}
                    >
                        {action}
                    </Button>
                </div>
            )}
            {canChange && confirm && (
                <Dialog
                    open
                    fullWidth
                    maxWidth="xs"
                    onClose={pending ? undefined : () => setConfirm(false)}
                    aria-labelledby="status-title"
                >
                    <DialogTitle id="status-title">{action} пользователя?</DialogTitle>
                    <DialogContent>
                        <Typography className="wrap-anywhere" sx={{ fontWeight: 600 }}>
                            {user.email}
                        </Typography>
                        <Typography
                            variant="body2"
                            color="text.secondary"
                            className="wrap-anywhere"
                        >
                            {user.userId}
                        </Typography>
                        <Typography sx={{ mt: 2 }}>
                            {active
                                ? 'Пользователь не сможет войти в аккаунт или обновить сессию.'
                                : 'Пользователь снова сможет войти в аккаунт.'}
                        </Typography>
                    </DialogContent>
                    <DialogActions sx={{ px: 3, pt: 0, pb: 3, flexWrap: 'wrap', rowGap: 1 }}>
                        <Button disabled={pending} onClick={() => setConfirm(false)}>
                            Отмена
                        </Button>
                        <Button
                            disabled={pending}
                            variant="contained"
                            disableElevation
                            color={active ? 'error' : 'primary'}
                            onClick={changeStatus}
                        >
                            {pending ? 'Сохраняем…' : action}
                        </Button>
                    </DialogActions>
                </Dialog>
            )}
        </>
    );
}
