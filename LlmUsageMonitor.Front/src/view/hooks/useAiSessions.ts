import { useQuery } from "@tanstack/react-query";
import { getAiSessionsOptions } from "@/core/apis/generated/@tanstack/react-query.gen";

/** The AI sessions shared by the Dashboard and Sessions pages: one cache entry, refreshed every 5 s and on focus. */
export const useAiSessions = () => useQuery({ ...getAiSessionsOptions(), refetchInterval: 5_000, refetchOnWindowFocus: true });
