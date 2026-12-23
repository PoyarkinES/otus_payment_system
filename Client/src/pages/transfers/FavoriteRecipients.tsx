import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import IconButton from '@mui/material/IconButton';
import ListItemButton from '@mui/material/ListItemButton';
import SvgIcon from '@mui/material/SvgIcon';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useState } from 'react';
import { z } from 'zod';

const favoritesSchema = z.array(
    z.object({
        id: z.guid().toLowerCase(),
        name: z.string().trim().min(1).max(40),
    }),
);
type Favorite = z.infer<typeof favoritesSchema>[number];

function useFavorites(owner: string) {
    const key = 'otus-pay:recipients:' + owner.toLowerCase();
    const [items, setItems] = useState<Favorite[]>(() => {
        try {
            const saved = localStorage.getItem(key);
            return saved ? favoritesSchema.parse(JSON.parse(saved)) : [];
        } catch {
            return [];
        }
    });
    const [error, setError] = useState('');
    function save(next: Favorite[]) {
        try {
            if (next.length) localStorage.setItem(key, JSON.stringify(next));
            else localStorage.removeItem(key);
            setItems(next);
            setError('');
            return true;
        } catch {
            setError('Не удалось сохранить избранное. Проверьте настройки браузера.');
            return false;
        }
    }
    function remove(id: string) {
        return save(items.filter((item) => item.id !== id));
    }
    return { items, save, remove, error, clearError: () => setError('') };
}

export function FavoriteButton({ owner, recipient }: { owner: string; recipient: string }) {
    const { items, save, remove, error, clearError } = useFavorites(owner);
    const [open, setOpen] = useState(false);
    const [name, setName] = useState('');
    const id = recipient.toLowerCase();
    const saved = items.some((item) => item.id === id);

    if (saved) {
        return (
            <>
                <Button onClick={() => remove(id)}>Убрать из избранного</Button>
                {error && <Alert severity="error">{error}</Alert>}
            </>
        );
    }
    return (
        <>
            <Button
                onClick={() => {
                    clearError();
                    setOpen(true);
                }}
            >
                В избранное
            </Button>
            {open && (
                <Dialog
                    open
                    fullWidth
                    maxWidth="xs"
                    onClose={() => setOpen(false)}
                    aria-labelledby="favorite-title"
                >
                    <form
                        onSubmit={(event) => {
                            event.preventDefault();
                            if (name.trim() && save([{ id, name: name.trim() }, ...items])) {
                                setName('');
                                setOpen(false);
                            }
                        }}
                    >
                        <DialogTitle id="favorite-title">Добавить в избранное</DialogTitle>
                        <DialogContent>
                            <div className="grid gap-4">
                                <Typography className="wrap-anywhere">{id}</Typography>
                                <TextField
                                    autoFocus
                                    fullWidth
                                    autoComplete="off"
                                    label="Имя в избранном"
                                    value={name}
                                    onChange={(event) => setName(event.target.value)}
                                    slotProps={{ htmlInput: { maxLength: 40 } }}
                                    helperText="Имя и UUID сохранятся только в этом браузере для вашего аккаунта."
                                />
                                {error && <Alert severity="error">{error}</Alert>}
                            </div>
                        </DialogContent>
                        <DialogActions sx={{ px: 3, pt: 0, pb: 3 }}>
                            <Button onClick={() => setOpen(false)}>Отмена</Button>
                            <Button
                                type="submit"
                                variant="contained"
                                disableElevation
                                disabled={!name.trim()}
                            >
                                Сохранить
                            </Button>
                        </DialogActions>
                    </form>
                </Dialog>
            )}
        </>
    );
}

export function FavoritePicker({
    owner,
    onSelect,
}: {
    owner: string;
    onSelect: (id: string) => void;
}) {
    const { items, remove, error, clearError } = useFavorites(owner);
    const [open, setOpen] = useState(false);
    if (!items.length) return null;
    return (
        <>
            <Button
                type="button"
                variant="outlined"
                sx={{ minHeight: 44 }}
                onClick={() => {
                    clearError();
                    setOpen(true);
                }}
            >
                Избранные получатели
            </Button>
            {open && (
                <Dialog
                    open
                    fullWidth
                    maxWidth="sm"
                    onClose={() => setOpen(false)}
                    aria-labelledby="favorites-title"
                >
                    <DialogTitle id="favorites-title">Избранные получатели</DialogTitle>
                    <DialogContent>
                        {error && <Alert severity="error">{error}</Alert>}
                        <ul className="m-0 list-none divide-y divide-divider p-0">
                            {items.map(({ id, name }) => (
                                <li key={id} className="flex items-center gap-1">
                                    <ListItemButton
                                        component="button"
                                        type="button"
                                        onClick={() => {
                                            onSelect(id);
                                            setOpen(false);
                                        }}
                                        sx={{ minWidth: 0, px: 1, borderRadius: 1 }}
                                    >
                                        <span className="grid min-w-0 gap-1 wrap-anywhere">
                                            <strong>{name}</strong>
                                            <Typography
                                                component="span"
                                                variant="body2"
                                                color="text.secondary"
                                            >
                                                {id}
                                            </Typography>
                                        </span>
                                    </ListItemButton>
                                    <IconButton
                                        type="button"
                                        aria-label={'Удалить ' + name + ' из избранного'}
                                        onClick={() => remove(id)}
                                        sx={{ width: 44, height: 44 }}
                                    >
                                        <SvgIcon
                                            sx={{
                                                fill: 'none',
                                                stroke: 'currentColor',
                                                strokeWidth: 1.75,
                                                fontSize: 20,
                                            }}
                                        >
                                            <path d="M3 6h18M9 6V3h6v3m3 0-1 15H7L6 6m4 4v7m4-7v7" />
                                        </SvgIcon>
                                    </IconButton>
                                </li>
                            ))}
                        </ul>
                    </DialogContent>
                    <DialogActions sx={{ px: 3, pb: 2 }}>
                        <Button type="button" onClick={() => setOpen(false)}>
                            Закрыть
                        </Button>
                    </DialogActions>
                </Dialog>
            )}
        </>
    );
}
