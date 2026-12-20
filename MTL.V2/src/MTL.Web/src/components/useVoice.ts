import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
type Features={pwa:boolean;zaloText:boolean;zaloVoice:boolean;hasKey:boolean;maxSeconds:number;directPrint:boolean;linked?:string}
export function useVoice(enabled:boolean) {
  return useQuery({queryKey:['voice-features'],queryFn:()=>api.get<Features>('/api/voice'),enabled,retry:false,gcTime:0})
}
