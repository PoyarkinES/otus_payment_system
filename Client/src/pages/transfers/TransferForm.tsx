import Button from '@mui/material/Button';
import InputAdornment from '@mui/material/InputAdornment';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import { z } from 'zod';

import { useAmountVisibility } from '@/pages/wallets/AmountVisibility';
import { formatAmount } from '@/pages/wallets/formatAmount';
import {
    getBffTransfersQueryKey,
    useBffMe,
    useBffWallets,
} from '@/shared/api/generated/endpoints/bff/bff';
import { newGuid } from '@/shared/api/newGuid';
import { isApiProblem } from '@/shared/api/problem';
import {
    createTransfer,
    transferQueryKey,
    type Transfer,
    type TransferRequest,
} from '@/shared/api/transfers';
import { amountTypography } from '@/shared/theme/theme';
import { ErrorState } from '@/shared/ui/ErrorState';
import { LoadingState } from '@/shared/ui/LoadingState';
import { FavoritePicker } from './FavoriteRecipients';

const guid = z.guid();

function validateRecipient(id: string, sender: string) {
    if (!guid.safeParse(id).success || id === '00000000-0000-0000-0000-000000000000')
        return 'Введите корректный UUID получателя.';
    if (id === sender.toLowerCase()) return 'Нельзя перевести деньги самому себе.';
}

function validateAmount(input: string, available: number) {
    if (!/^\d+([.,]\d{1,4})?$/.test(input) || Number(input.replace(',', '.')) <= 0)
        return 'Введите положительную сумму до 4 знаков после запятой.';
    const value = Number(input.replace(',', '.'));
    if (value > available) return 'Недостаточно средств на кошельке.';
    if (!Number.isSafeInteger(Math.round(value * 10000))) return 'Сумма слишком велика.';
}

export function TransferForm() {
    const me = useBffMe();
    const wallets = useBffWallets({ recentOperations: 0 });
    const { hidden } = useAmountVisibility();
    const navigate = useNavigate();
    const client = useQueryClient();
    const { state } = useLocation();
    // В историю браузера передаём только ID. Кеш перевода очищается при смене аккаунта.
    const [repeat] = useState(() => {
        if (typeof state?.repeatId !== 'string') return;
        const previous = client.getQueryData<Transfer>(transferQueryKey(state.repeatId));
        if (
            previous?.status === 'Completed' &&
            previous.currency === 'RUB' &&
            previous.id === state.repeatId &&
            me.data?.status === 200 &&
            previous.fromUserId === me.data.data.userId
        )
            return previous;
    });
    const [recipient, setRecipient] = useState(repeat?.toUserId ?? '');
    const [amount, setAmount] = useState<string>(() => {
        if (repeat) return hidden ? '' : String(repeat.amount).replace('.', ',');
        return typeof state?.amount === 'string' ? state.amount : '';
    });
    const [request, setRequest] = useState<TransferRequest | null>(null);
    // Уведомление о смене isPending может прийти уже после второго клика.
    const submitting = useRef(false);
    const send = useMutation({
        mutationFn: createTransfer,
        retry: false,
        onError: () => {
            submitting.current = false;
        },
        onSuccess: () => {
            void client.invalidateQueries({ queryKey: getBffTransfersQueryKey() });
        },
    });

    if (request) {
        const { error, isPending } = send;
        // Payments запоминает и окончательный отказ при недоступности Identity.
        const rejected =
            isApiProblem(error) &&
            ([400, 403, 404].includes(error.status) ||
                error.code === 'RecipientValidationUnavailable');
        const uncertain = error && !rejected;
        return (
            <section aria-label="Подтверждение перевода" className="grid gap-4">
                <Typography component="h2" variant="h5">
                    Проверьте перевод
                </Typography>
                <Typography
                    sx={{
                        ...amountTypography,
                        fontSize: '2rem',
                        fontWeight: 650,
                        overflowWrap: 'anywhere',
                    }}
                >
                    {formatAmount(request.amount, request.currency)}
                </Typography>
                <div>
                    <Typography color="text.secondary">Получатель</Typography>
                    <Typography className="wrap-anywhere">{request.toUserId}</Typography>
                </div>
                {error && <ErrorState error={error} />}
                {uncertain && (
                    <Typography>
                        Результат пока неизвестен. Проверьте историю или повторите запрос. Повторный
                        запрос не создаст второй перевод.
                    </Typography>
                )}
                <div className="grid gap-3 sm:flex sm:flex-wrap">
                    {!rejected && (
                        <Button
                            variant="contained"
                            disableElevation
                            sx={{ minHeight: 44 }}
                            disabled={isPending || send.isSuccess}
                            onClick={() => {
                                if (submitting.current) return;
                                submitting.current = true;
                                send.mutate(request, {
                                    onSuccess: (id) =>
                                        void navigate('/transfers/' + id, { replace: true }),
                                });
                            }}
                        >
                            {isPending
                                ? 'Отправляем…'
                                : uncertain
                                  ? 'Повторить запрос'
                                  : 'Подтвердить перевод'}
                        </Button>
                    )}
                    {!uncertain && (
                        <Button
                            variant="outlined"
                            sx={{ minHeight: 44 }}
                            disabled={isPending || send.isSuccess}
                            onClick={() => {
                                send.reset();
                                setRequest(null);
                            }}
                        >
                            Изменить
                        </Button>
                    )}
                </div>
            </section>
        );
    }

    if (me.error || wallets.error)
        return (
            <ErrorState
                error={me.error ?? wallets.error}
                onRetry={() => {
                    void me.refetch();
                    void wallets.refetch();
                }}
            />
        );
    if (me.data?.status !== 200 || wallets.data?.status !== 200)
        return <LoadingState label="Загружаем кошелёк…" />;
    const wallet = wallets.data.data.wallets.find((item) => item.currency === 'RUB');
    if (wallet?.status !== 'Active') {
        return (
            <div className="grid justify-items-start gap-3">
                <Typography>Переводы доступны только с активного рублёвого кошелька.</Typography>
                <Button component={Link} to="/wallets" variant="outlined">
                    Перейти к кошелькам
                </Button>
            </div>
        );
    }

    const toUserId = recipient.trim().toLowerCase();
    const recipientError = validateRecipient(toUserId, me.data.data.userId);
    const amountError = validateAmount(amount, wallet.available);
    const invalid = Boolean(recipientError || amountError);
    return (
        <form
            className="grid min-w-0 gap-5"
            onSubmit={(event) => {
                event.preventDefault();
                if (!invalid)
                    setRequest({
                        toUserId,
                        amount: Number(amount.replace(',', '.')),
                        currency: 'RUB',
                        idempotencyKey: newGuid(),
                    });
            }}
        >
            <div className="flex flex-wrap items-baseline justify-between gap-2">
                <Typography component="h2" variant="h5">
                    Новый перевод
                </Typography>
                <Typography color="text.secondary">
                    Доступно{' '}
                    <strong style={amountTypography}>
                        {hidden ? '••••' : formatAmount(wallet.available, wallet.currency)}
                    </strong>
                </Typography>
            </div>
            <div className="grid min-w-0 gap-4 lg:grid-cols-[minmax(0,1.8fr)_minmax(0,1fr)]">
                <TextField
                    fullWidth
                    label="UUID получателя"
                    value={recipient}
                    autoComplete="off"
                    slotProps={{
                        htmlInput: { autoCapitalize: 'none', spellCheck: false },
                        inputLabel: { shrink: true },
                    }}
                    onChange={(event) => setRecipient(event.target.value)}
                    error={!!recipient && !!recipientError}
                    helperText={
                        (recipient && recipientError) ||
                        'Получатель может найти свой UUID в профиле.'
                    }
                />
                <TextField
                    fullWidth
                    label="Сумма перевода"
                    value={amount}
                    autoComplete="off"
                    onChange={(event) => setAmount(event.target.value)}
                    slotProps={{
                        inputLabel: { shrink: true },
                        htmlInput: { inputMode: 'decimal' },
                        input: {
                            endAdornment: <InputAdornment position="end">RUB</InputAdornment>,
                        },
                    }}
                    error={!!amount && !!amountError}
                    helperText={
                        (amount && amountError) ||
                        (hidden && repeat && !amount
                            ? 'Суммы скрыты. Введите сумму нового перевода.'
                            : 'До 4 знаков после запятой.')
                    }
                />
            </div>
            <div className="grid gap-3 sm:flex sm:flex-wrap">
                <Button
                    type="submit"
                    variant="contained"
                    disableElevation
                    sx={{ minHeight: 44, px: 4 }}
                    disabled={invalid}
                >
                    Продолжить
                </Button>
                <FavoritePicker
                    key={me.data.data.userId}
                    owner={me.data.data.userId}
                    onSelect={setRecipient}
                />
            </div>
        </form>
    );
}
