import React, { useEffect, useState } from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { authSessionEndedEvent } from "@elsa-workflows/studio-sdk";

export function QueryProvider({ children }: { children: React.ReactNode }) {
  const [client] = useState(() => new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: 30_000,
        refetchOnWindowFocus: true,
        retry: 1
      }
    }
  }));
  // The next user must not see what this one loaded.
  useEffect(() => {
    const clear = () => client.clear();
    window.addEventListener(authSessionEndedEvent, clear);
    return () => window.removeEventListener(authSessionEndedEvent, clear);
  }, [client]);

  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}
