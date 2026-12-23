import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import SvgIcon from '@mui/material/SvgIcon';
import Paper from '@mui/material/Paper';
import Typography from '@mui/material/Typography';
import { useQueryClient } from '@tanstack/react-query';
import { useEffect } from 'react';
import { Link, useParams } from 'react-router';

import { AmountVisibilityButton, useAmountVisibility } from '@/pages/wallets/AmountVisibility';
import { formatAmount } from '@/pages/wallets/formatAmount';
import {
    getBffTransfersQueryKey,
    getBffWalletsQueryKey,
    useBffMe,
    useBffTransfers,
} from '@/shared/api/generated/endpoints/bff/bff';
import type { BffTransferResult } from '@/shared/api/generated/model';
import { isFinal, useTransfer } from '@/shared/api/transfers';
import { amountTypography } from '@/shared/theme/theme';
import { CopyUuid } from '@/shared/ui/CopyUuid';
import { ErrorState } from '@/shared/ui/ErrorState';
import { LoadingState } from '@/shared/ui/LoadingState';
import { TransferForm } from './TransferForm';
import { FavoriteButton } from './FavoriteRecipients';

const date = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'medium', timeStyle: 'short' });

const statuses: Record<string, string> = {
    Created: 'Перевод принят',
    Held: 'Средства зарезервированы',
    Confirming: 'Уточняем результат',
    Completed: 'Перевод выполнен',
    Failed: 'Перевод отклонён',
};

function statusColor(status: string) {
    if (status === 'Completed') return 'success.main';
    if (status === 'Failed') return 'error.main';
    return 'primary.dark';
}

function explanation(transfer: BffTransferResult) {
    switch (transfer.status) {
        case 'Created':
            return 'Заявка на перевод принята. Статус обновится автоматически.';
        case 'Held':
            return 'Деньги в резерве. Дождитесь окончания проверки.';
        case 'Confirming':
            return 'Статус перевода пока неизвестен. Не отправляйте перевод повторно. Статус обновится автоматически.';
        case 'Failed':
            switch (transfer.failureCode) {
                case 'FraudBlocked':
                case 'FallbackBlocked':
                    return 'Перевод не прошёл проверку безопасности.';
                case 'WalletHoldRejected':
                    return 'Не удалось зарезервировать деньги. Проверьте доступный остаток и статус кошелька.';
                case 'InsufficientFunds':
                    return 'Недостаточно средств на кошельке.';
                case 'HoldReleaseFailed':
                    return 'Не удалось освободить резерв. Обратитесь в поддержку с номером перевода.';
                case 'WalletAccessDenied':
                    return 'Нет доступа к кошельку отправителя.';
                case 'SourceWalletNotFound':
                    return 'Рублёвый кошелёк отправителя не найден.';
                default:
                    return transfer.failureMessage || 'Не удалось выполнить перевод.';
            }
    }
}

function CompletedActions({ transfer }: { transfer: BffTransferResult }) {
    const me = useBffMe();
    if (me.data?.status !== 200 || me.data.data.userId !== transfer.fromUserId) return null;
    return (
        <>
            <Button
                component={Link}
                to="/transfers"
                state={{ repeatId: transfer.id }}
                variant="outlined"
                sx={{ minHeight: 44 }}
            >
                Повторить перевод
            </Button>
            <FavoriteButton
                key={transfer.toUserId}
                owner={transfer.fromUserId}
                recipient={transfer.toUserId}
            />
        </>
    );
}

function TransferDetails({ id }: { id: string }) {
    const { hidden } = useAmountVisibility();
    const client = useQueryClient();
    const { data, error, refetch, isPending } = useTransfer(id);
    const status = data?.status;
    const walletId = data?.sourceWalletId;
    useEffect(() => {
        if (!status) return;
        void client.invalidateQueries({ queryKey: getBffTransfersQueryKey() });
        void client.invalidateQueries({ queryKey: getBffWalletsQueryKey() });
        if (walletId)
            void client.invalidateQueries({
                queryKey: ['/api/wallets/' + encodeURIComponent(walletId) + '/operations'],
            });
    }, [client, id, status, walletId]);

    if (isPending) return <LoadingState label="Проверяем статус перевода…" />;
    return (
        <div className="grid min-w-0 justify-items-start gap-4">
            {error && <ErrorState error={error} onRetry={() => refetch()} />}
            {data && (
                <>
                    <div role="status" className="grid gap-1">
                        <Typography
                            component="h2"
                            variant="h5"
                            sx={{ color: statusColor(data.status) }}
                        >
                            {statuses[data.status] ?? 'Статус уточняется'}
                        </Typography>
                        {data.status !== 'Completed' && (
                            <Typography>{explanation(data)}</Typography>
                        )}
                    </div>
                    <Typography
                        sx={{
                            ...amountTypography,
                            fontSize: '2rem',
                            fontWeight: 650,
                            overflowWrap: 'anywhere',
                        }}
                    >
                        {hidden ? '••••' : formatAmount(data.amount, data.currency)}
                    </Typography>
                    <dl className="m-0 grid min-w-0 gap-4 lg:grid-cols-2 lg:gap-8">
                        <div>
                            <Typography component="dt" color="text.secondary">
                                Получатель
                            </Typography>
                            <Typography component="dd" className="m-0 wrap-anywhere">
                                <CopyUuid
                                    value={data.toUserId}
                                    label="Скопировать UUID получателя"
                                />
                            </Typography>
                        </div>
                        <div>
                            <Typography component="dt" color="text.secondary">
                                Номер перевода
                            </Typography>
                            <Typography component="dd" className="m-0 wrap-anywhere">
                                {data.id}
                            </Typography>
                        </div>
                    </dl>
                    {isFinal(data.status) && (
                        <div className="grid w-full gap-3 sm:flex sm:flex-wrap">
                            <Button
                                component={Link}
                                to="/transfers"
                                variant="contained"
                                disableElevation
                                sx={{ minHeight: 44 }}
                            >
                                Новый перевод
                            </Button>
                            {data.status === 'Completed' &&
                                data.currency === 'RUB' &&
                                data.id === id && <CompletedActions transfer={data} />}
                        </div>
                    )}
                </>
            )}
        </div>
    );
}

function TransferHistory({ selected }: { selected?: string }) {
    const { hidden } = useAmountVisibility();
    const { data, error, isPending, refetch, isFetching } = useBffTransfers(
        { limit: 100 },
        {
            query: {
                refetchInterval: ({ state }) => {
                    const result = state.data;
                    if (state.error || result?.status !== 200) return false;
                    return result.data.transfers.some(
                        (item) => item.id !== selected && !isFinal(item.status),
                    )
                        ? 10000
                        : false;
                },
            },
        },
    );
    const transfers = data?.status === 200 ? data.data.transfers : [];
    return (
        <Paper
            component="section"
            aria-labelledby="outgoing-heading"
            elevation={0}
            className="min-w-0 p-4 sm:p-7"
            sx={{ borderRadius: 3 }}
        >
            <div className="mb-3 flex items-center justify-between gap-1">
                <Typography
                    variant="h5"
                    component="h2"
                    id="outgoing-heading"
                    sx={{ fontSize: { xs: '1.2rem', sm: '1.5rem' } }}
                >
                    Исходящие переводы
                </Typography>
                <IconButton
                    aria-label="Обновить историю переводов"
                    title="Обновить историю переводов"
                    disabled={isFetching}
                    onClick={() => void refetch()}
                    sx={{ width: 44, height: 44 }}
                >
                    <SvgIcon
                        sx={{
                            fill: 'none',
                            stroke: 'currentColor',
                            strokeWidth: 1.75,
                            strokeLinecap: 'round',
                            strokeLinejoin: 'round',
                        }}
                    >
                        <path d="M20 5v6h-6M20 11a8 8 0 1 0-1.6 6.1" />
                    </SvgIcon>
                </IconButton>
            </div>
            {isPending && <LoadingState label="Загружаем переводы…" />}
            {error && <ErrorState error={error} onRetry={() => refetch()} />}
            {!isPending && !error && !transfers.length && (
                <Typography color="text.secondary">Исходящих переводов пока нет</Typography>
            )}
            {!!transfers.length && (
                <ul className="m-0 list-none divide-y divide-divider p-0">
                    {transfers.map((transfer) => (
                        <li key={transfer.id}>
                            <Link
                                to={'/transfers/' + transfer.id}
                                aria-current={selected === transfer.id ? 'page' : undefined}
                                className="grid min-w-0 gap-2 rounded-xl px-2 py-4 text-inherit no-underline hover:bg-background-default focus-visible:outline-primary sm:grid-cols-[minmax(0,1fr)_auto] sm:items-center"
                            >
                                <div className="grid min-w-0 gap-1">
                                    <div className="flex flex-wrap items-baseline gap-x-3">
                                        <Typography
                                            sx={{
                                                fontWeight: 600,
                                                color: statusColor(transfer.status),
                                            }}
                                        >
                                            {statuses[transfer.status] ?? 'Статус уточняется'}
                                        </Typography>
                                        <Typography
                                            component="time"
                                            dateTime={transfer.createdAt}
                                            variant="body2"
                                            color="text.secondary"
                                        >
                                            {date.format(new Date(transfer.createdAt))}
                                        </Typography>
                                    </div>
                                    <Typography variant="body2" className="wrap-anywhere">
                                        {transfer.toUserId}
                                    </Typography>
                                </div>
                                <Typography
                                    sx={{
                                        ...amountTypography,
                                        fontWeight: 600,
                                        overflowWrap: 'anywhere',
                                    }}
                                >
                                    {hidden
                                        ? '••••'
                                        : formatAmount(transfer.amount, transfer.currency)}
                                </Typography>
                            </Link>
                        </li>
                    ))}
                </ul>
            )}
            {transfers.length === 100 && (
                <Typography color="text.secondary">Показаны последние 100 переводов.</Typography>
            )}
        </Paper>
    );
}

export function TransfersPage() {
    const { id } = useParams();
    return (
        <section className="grid min-w-0 gap-4 sm:gap-6">
            <div className="flex items-center justify-between gap-2">
                <Typography
                    variant="h3"
                    component="h1"
                    sx={{ fontSize: { xs: '2rem', sm: '2.75rem' } }}
                >
                    Переводы
                </Typography>
                <AmountVisibilityButton />
            </div>
            <Paper
                elevation={0}
                className="min-w-0 p-5 sm:p-8"
                sx={{ borderRadius: 3, bgcolor: 'primary.light' }}
            >
                {id ? <TransferDetails id={id} /> : <TransferForm />}
            </Paper>
            <TransferHistory selected={id} />
        </section>
    );
}
