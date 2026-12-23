import Alert from '@mui/material/Alert';
import AlertTitle from '@mui/material/AlertTitle';
import Button from '@mui/material/Button';
import Typography from '@mui/material/Typography';

import { describeError } from '@/shared/api/describeError';

type ErrorStateProps = {
    error: unknown;
    onRetry?: () => void;
};

export function SupportCode({ id }: { id: string }) {
    return (
        <Typography variant="caption" component="div" className="mt-1 wrap-anywhere">
            Код для поддержки: {id}
        </Typography>
    );
}

/** Ошибка запроса глазами пользователя: что случилось, что делать и код для поддержки. */
export function ErrorState({ error, onRetry }: ErrorStateProps) {
    const { title, detail, correlationId } = describeError(error);

    return (
        <Alert
            severity="error"
            action={
                onRetry && (
                    <Button color="inherit" size="small" onClick={onRetry}>
                        Повторить
                    </Button>
                )
            }
        >
            <AlertTitle>{title}</AlertTitle>
            {detail && <Typography variant="body2">{detail}</Typography>}
            {correlationId && <SupportCode id={correlationId} />}
        </Alert>
    );
}
