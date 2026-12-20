import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
type Features={pwa:boolean;zaloText:boolean;zaloVoice:boolean;hasKey:boolean;maxSeconds:number;botName?:string;directPrint:boolean;linked?:string}
export function useVoice(enabled:boolean,pollLink=false) {
  return useQuery({queryKey:['voice-features'],queryFn:()=>api.get<Features>('/api/voice'),enabled,retry:false,gcTime:0,
    refetchInterval:q=>pollLink && q.state.data?.linked!=='Active' && !q.state.error ? 5000 : false})
}
