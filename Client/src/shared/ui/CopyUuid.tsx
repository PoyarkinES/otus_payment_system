import IconButton from '@mui/material/IconButton';
import Snackbar from '@mui/material/Snackbar';
import SvgIcon from '@mui/material/SvgIcon';
import { useState } from 'react';

export function CopyUuid({ value, label }: { value: string; label: string }) {
    const [message, setMessage] = useState('');
    async function copy() {
        try {
            await navigator.clipboard.writeText(value);
            setMessage('UUID скопирован');
        } catch {
            setMessage('Нет доступа к буферу обмена. Скопируйте UUID вручную.');
        }
    }

    return (
        <span className="flex items-start gap-1">
            <span className="min-w-0 select-all wrap-anywhere">{value}</span>
            <IconButton
                type="button"
                color="primary"
                title={label}
                aria-label={label}
                onClick={copy}
                sx={{ mt: -1, width: 42, height: 42 }}
            >
                <SvgIcon
                    sx={{ fill: 'none', stroke: 'currentColor', strokeWidth: 1.75, fontSize: 21 }}
                >
                    <rect x="8" y="8" width="12" height="13" rx="2" />
                    <path d="M15 5V4a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h1" />
                </SvgIcon>
            </IconButton>
            <Snackbar
                key={message}
                open={!!message}
                message={message}
                autoHideDuration={3500}
                onClose={() => setMessage('')}
                anchorOrigin={{ vertical: 'top', horizontal: 'center' }}
            />
        </span>
    );
}
