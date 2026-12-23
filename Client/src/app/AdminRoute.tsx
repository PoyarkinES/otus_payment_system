import Alert from '@mui/material/Alert';
import { Outlet } from 'react-router';

import { CurrentAccount } from '@/pages/profile/CurrentAccount';

export function AdminRoute() {
    return (
        <CurrentAccount>
            {({ isActiveAdmin, claims }) =>
                isActiveAdmin ? (
                    <Outlet context={claims.userId} />
                ) : (
                    <Alert severity="warning">Недостаточно прав</Alert>
                )
            }
        </CurrentAccount>
    );
}
