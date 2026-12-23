import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import SvgIcon from '@mui/material/SvgIcon';
import Typography from '@mui/material/Typography';
import { useState } from 'react';
import type { BffWalletOperationResult } from '@/shared/api/generated/model';
import { amountTypography, incomingOperationColors } from '@/shared/theme/theme';
import { formatAmount } from './formatAmount';

const operationTypes: Readonly<
    Partial<Record<string, { label: string; icon: string; sign: string }>>
> = {
    TopUp: { label: 'Пополнение', icon: '+', sign: '+' },
    Withdrawal: { label: 'Списание', icon: '−', sign: '−' },
    TransferIn: { label: 'Входящий перевод', icon: '↙', sign: '+' },
    TransferOut: { label: 'Исходящий перевод', icon: '↗', sign: '−' },
    Fee: { label: 'Комиссия', icon: '−', sign: '−' },
    Refund: { label: 'Возврат', icon: '↩', sign: '+' },
};

const date = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' });
const dateTime = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'long', timeStyle: 'long' });

export function OperationRow({
    operation,
    hidden,
}: {
    operation: BffWalletOperationResult;
    hidden: boolean;
}) {
    const [open, setOpen] = useState(false);
    const timestamp = Date.parse(operation.createdAt ?? '');
    const type = operation.type ? operationTypes[operation.type] : undefined;
    const incoming = type?.sign === '+';
    const label = type?.label ?? operation.type ?? 'Операция';
    const money = (value: number, sign?: string) =>
        hidden ? '••••' : formatAmount(value, operation.currency, sign);
    const amount = money(operation.amount, type?.sign);
    return (
        <>
            <Box
                component="button"
                type="button"
                aria-haspopup="dialog"
                onClick={() => setOpen(true)}
                className="grid w-full cursor-pointer items-center gap-2 rounded-lg py-3 text-left hover:bg-background-default focus-visible:outline-primary sm:gap-3"
                sx={{
                    gridTemplateColumns: {
                        xs: 'auto minmax(0, 1fr) fit-content(44%) auto',
                        sm: 'auto minmax(0, 1fr) minmax(0, 0.7fr) minmax(0, 0.7fr) auto',
                    },
                }}
            >
                <Box
                    component="span"
                    aria-hidden
                    className="grid place-items-center"
                    sx={{
                        width: 34,
                        height: 34,
                        bgcolor: incoming ? incomingOperationColors.background : 'action.selected',
                        borderRadius: 1,
                        fontSize: '1.25rem',
                        color: incoming ? incomingOperationColors.foreground : 'primary.dark',
                    }}
                >
                    {type?.icon ?? '·'}
                </Box>
                <span className="grid min-w-0 sm:contents">
                    <span className="grid min-w-0">
                        <Typography
                            component="span"
                            sx={{ fontWeight: 600, overflowWrap: 'anywhere' }}
                        >
                            {label}
                        </Typography>
                        {operation.description && (
                            <Typography
                                component="span"
                                variant="body2"
                                color="text.secondary"
                                sx={{ overflowWrap: 'anywhere' }}
                            >
                                {operation.description}
                            </Typography>
                        )}
                    </span>
                    <Typography component="span" variant="body2" color="text.secondary">
                        {Number.isFinite(timestamp) ? (
                            <time dateTime={operation.createdAt}>{date.format(timestamp)}</time>
                        ) : (
                            '—'
                        )}
                    </Typography>
                </span>
                <Typography
                    component="span"
                    className="text-right"
                    sx={{
                        ...amountTypography,
                        fontWeight: 600,
                        overflowWrap: 'anywhere',
                        color: incoming ? incomingOperationColors.foreground : 'text.primary',
                    }}
                >
                    {amount}
                </Typography>
                <SvgIcon sx={{ fontSize: 18, color: 'text.secondary' }}>
                    <path d="m9 6 6 6-6 6" fill="none" stroke="currentColor" strokeWidth="2" />
                </SvgIcon>
            </Box>
            {open && (
                <Dialog
                    open
                    onClose={() => setOpen(false)}
                    aria-labelledby="operation-title"
                    fullWidth
                    maxWidth="xs"
                >
                    <DialogTitle id="operation-title">Детали операции</DialogTitle>
                    <DialogContent>
                        <div className="grid gap-1 wrap-anywhere">
                            <Typography>{label}</Typography>
                            <Typography
                                sx={{
                                    ...amountTypography,
                                    fontSize: '1.8rem',
                                    fontWeight: 650,
                                    color: incoming
                                        ? incomingOperationColors.foreground
                                        : 'text.primary',
                                }}
                            >
                                {amount}
                            </Typography>
                            {Number.isFinite(timestamp) && (
                                <Typography
                                    component="time"
                                    dateTime={operation.createdAt}
                                    color="text.secondary"
                                    variant="body2"
                                >
                                    {dateTime.format(timestamp)}
                                </Typography>
                            )}
                            {operation.description && (
                                <Typography sx={{ mt: 1 }}>{operation.description}</Typography>
                            )}
                        </div>
                        <Box
                            component="dl"
                            className="mt-5 grid gap-3 wrap-anywhere"
                            sx={{ '& dt': { color: 'text.secondary', typography: 'body2' } }}
                        >
                            <div>
                                <dt>Баланс до</dt>
                                <dd style={amountTypography}>{money(operation.balanceBefore)}</dd>
                            </div>
                            <div>
                                <dt>Баланс после</dt>
                                <dd style={amountTypography}>{money(operation.balanceAfter)}</dd>
                            </div>
                            <div>
                                <dt>ID операции</dt>
                                <dd>{operation.id}</dd>
                            </div>
                            {operation.referenceId && (
                                <div>
                                    <dt>Связанный ID</dt>
                                    <dd>{operation.referenceId}</dd>
                                </div>
                            )}
                        </Box>
                    </DialogContent>
                    <DialogActions sx={{ px: 3, pt: 0, pb: 3 }}>
                        <Button variant="outlined" onClick={() => setOpen(false)}>
                            Закрыть
                        </Button>
                    </DialogActions>
                </Dialog>
            )}
        </>
    );
}

export function OperationList({
    operations,
    hidden,
}: {
    operations: BffWalletOperationResult[];
    hidden: boolean;
}) {
    return (
        <ul className="m-0 list-none divide-y divide-divider p-0">
            {operations.map((operation, index) => (
                <li key={operation.id ?? index}>
                    <OperationRow operation={operation} hidden={hidden} />
                </li>
            ))}
        </ul>
    );
}
