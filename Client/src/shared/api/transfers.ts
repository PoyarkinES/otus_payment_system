import { useQuery } from '@tanstack/react-query';
import { z } from 'zod';

import type { BffTransferResult } from '@/shared/api/generated/model';
import { apiFetch } from '@/shared/api/http';
import { isApiProblem } from '@/shared/api/problem';

export type TransferRequest = {
    toUserId: string;
    amount: number;
    currency: 'RUB';
    idempotencyKey: string;
};

const receipt = z.object({ transferId: z.guid() });

// OpenAPI Payments пока не описывает тело ответа 202. Повторяем только с исходным ключом.
export async function createTransfer({ idempotencyKey, ...body }: TransferRequest) {
    const response = await apiFetch<{ status: number; data: unknown }>('/api/transfers', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': idempotencyKey },
        body: JSON.stringify(body),
    });
    if (response.status !== 202) throw new Error('Не получен номер перевода.');
    return receipt.parse(response.data).transferId;
}

export function isFinal(status: string) {
    return status === 'Completed' || status === 'Failed';
}

export type Transfer = BffTransferResult & { sourceWalletId?: string | null };

export function transferQueryKey(id: string) {
    return ['/api/transfers/' + encodeURIComponent(id)] as const;
}

export function useTransfer(id: string) {
    return useQuery({
        queryKey: transferQueryKey(id),
        queryFn: async ({ signal, queryKey: [path] }) => {
            const { data } = await apiFetch<{ data: Transfer }>(path, { signal });
            return data;
        },
        refetchInterval: ({ state: { data, error } }) => {
            if (data && isFinal(data.status)) return false;
            if (isApiProblem(error) && [401, 403, 404].includes(error.status)) return false;
            return error ? 10000 : 2000;
        },
    });
}
