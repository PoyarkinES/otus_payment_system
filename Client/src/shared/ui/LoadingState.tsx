import Skeleton from '@mui/material/Skeleton';
import Typography from '@mui/material/Typography';

type LoadingStateProps = {
    label?: string;
};

export function LoadingState({ label = 'Загрузка…' }: LoadingStateProps) {
    return (
        <div role="status" className="grid w-full gap-1 py-4">
            <Typography color="text.secondary">{label}</Typography>
            <div aria-hidden="true">
                <Skeleton width="70%" />
                <Skeleton width="45%" />
            </div>
        </div>
    );
}
