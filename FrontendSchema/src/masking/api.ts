import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../api/client';
import type {
  AddIdentityDomainRequest,
  AddRuleRequest,
  CreatePolicyRequest,
  PolicyDetail,
  PolicySummary,
  PreviewMaskingRequest,
  PreviewMaskingResponse,
} from './types';

export function useMaskingPolicies(dataSourceId: string) {
  return useQuery({
    queryKey: ['masking-policies', dataSourceId],
    queryFn: () => api.get<PolicySummary[]>(`/api/data-sources/${dataSourceId}/masking-policies`),
    enabled: Boolean(dataSourceId),
    staleTime: 30_000,
  });
}

export function useMaskingPolicyDetail(policyId: string | null) {
  return useQuery({
    queryKey: ['masking-policy', policyId],
    queryFn: () => api.get<PolicyDetail>(`/api/masking-policies/${policyId}`),
    enabled: Boolean(policyId),
    staleTime: 15_000,
  });
}

export function useCreateMaskingPolicy(dataSourceId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreatePolicyRequest) =>
      api.post<{ id: string; version: number }>(`/api/data-sources/${dataSourceId}/masking-policies`, request),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['masking-policies', dataSourceId] });
    },
  });
}

export function useAddIdentityDomain(policyId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: AddIdentityDomainRequest) =>
      api.post<{ id: string }>(`/api/masking-policies/${policyId}/identity-domains`, request),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['masking-policy', policyId] });
      queryClient.invalidateQueries({ queryKey: ['masking-policies'] });
    },
  });
}

export function useAddMaskingRule(policyId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: AddRuleRequest) => api.post<{ id: string }>(`/api/masking-policies/${policyId}/rules`, request),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['masking-policy', policyId] });
      queryClient.invalidateQueries({ queryKey: ['masking-policies'] });
    },
  });
}

export function useActivateMaskingPolicy(policyId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => api.post<void>(`/api/masking-policies/${policyId}/activate`),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['masking-policy', policyId] });
      queryClient.invalidateQueries({ queryKey: ['masking-policies'] });
    },
  });
}

/**
 * Corre el pipeline real de enmascarado sobre valores que tipeó el analista (nunca datos reales
 * del cliente). Es un POST pero conceptualmente de solo cómputo — se modela como mutation porque
 * se dispara bajo demanda (botón "Previsualizar"), no como algo que TanStack Query deba cachear.
 */
export function usePreviewMasking(policyId: string) {
  return useMutation({
    mutationFn: (request: PreviewMaskingRequest) =>
      api.post<PreviewMaskingResponse>(`/api/masking-policies/${policyId}/preview`, request),
  });
}
