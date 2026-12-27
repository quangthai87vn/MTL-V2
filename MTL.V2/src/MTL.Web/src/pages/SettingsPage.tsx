import { BackupPanel } from '../components/BackupPanel'
import { openWoo } from '../lib/useWooJobs'
import { AppearanceSettings } from '../components/AppearanceSettings'
import { ZaloSettings } from '../components/ZaloSettings'
import { PrintSettings } from '../components/StorePrint'
import { MessageCircle, Palette, Printer } from 'lucide-react'
import { GoogleContactsSettings } from '../components/GoogleContactsSettings'
import { ContactRound, AlertTriangle, Building2, CalendarClock, CheckCircle2, DatabaseBackup, ExternalLink, ImagePlus, KeyRound, ReceiptText, RefreshCw, RotateCcw, Save, ShieldCheck, Store, Upload, X } from 'lucide-react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState, type ChangeEvent, type FormEvent } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { PageHeader } from '../components/PageHeader'
import { api } from '../lib/api'
import type { CompanySettings, InvoiceSettings } from '../types'

type WooConfiguration = {
  baseUrl?: string
  isEnabled: boolean
  hasCredentials: boolean
  credentialsReadable: boolean
  hasWebhookSecret: boolean
  webhookSecretReadable: boolean
  lastSuccessfulSyncAtUtc?: string
  lastError?: string
}

type RecoveryStatus = {
  agentHealthy: boolean
  executionEnabled: boolean
  target?: {
    releaseId: string
    displayName: string
    commitSha: string
    imageTag: string
    apiManifestDigest: string
    webManifestDigest: string
    apiRuntimeDigest: string
    webRuntimeDigest: string
    ciRunUrl: string
    maximumTestedDatabaseMigration: string
    verifiedAtUtc: string
    notes: string
  }
  preflight: {
    compatible: boolean
    latestDatabaseMigration?: string
    canonicalWriterRecordCount: number
    latestBackupFile?: string
    blockers: string[]
    checks: string[]
  }
  lastOperation?: {
    id: string
    state: 'Pending' | 'BackingUp' | 'Switching' | 'Succeeded' | 'Failed'
    targetReleaseId: string
    requestedBy: string
    reason: string
    requestedAtUtc: string
    completedAtUtc?: string
    backupFile?: string
    message?: string
  }
}

import { VoiceSettings } from '../components/VoiceSettings'
import { StaffBotPanel } from '../components/StaffBotPanel'

export function SettingsPage() {
  const [tab, setTab] = useState<'woo' | 'company' | 'invoice' | 'google' | 'zalo' | 'bot' | 'ai' | 'print' | 'appearance' | 'recovery' | 'backup'>(() =>
    new URLSearchParams(location.search).get('tab') === 'print' ? 'print' :
    new URLSearchParams(location.search).get('tab') === 'ai' ? 'ai' :
    new URLSearchParams(location.search).get('tab') === 'bot' ? 'bot' :
    new URLSearchParams(location.search).get('tab') === 'zalo' ? 'zalo' :
    new URLSearchParams(location.search).get('tab') === 'google' ? 'google' : 'woo')
  const { user } = useAuth()
  const [dirty, setDirty] = useState(false)
  function switchSection(next: typeof tab) {
    if (tab === next || (dirty && !window.confirm('Cấu hình chưa được lưu. Bỏ thay đổi và chuyển mục?'))) return
    setDirty(false)
    setTab(next)
  }
  useEffect(() => {
    if (!dirty) return
    function warn(event: BeforeUnloadEvent) { event.preventDefault(); event.returnValue = true }
    function checkLink(event: MouseEvent) {
      if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || event.button!==0) return
      const link = event.target instanceof Element && event.target.closest('a[href]')
      if (link instanceof HTMLAnchorElement && link.target!=='_blank' && link.pathname!==location.pathname &&
          !window.confirm('Cấu hình chưa được lưu. Bỏ thay đổi và rời trang?')) event.preventDefault()
    }
    window.addEventListener('beforeunload', warn)
    document.addEventListener('click', checkLink, true)
    return () => {
      window.removeEventListener('beforeunload', warn)
      document.removeEventListener('click', checkLink, true)
    }
  }, [dirty])
  return <>
    <PageHeader eyebrow="HỆ THỐNG" title="Cấu hình" description="Kết nối dịch vụ và thông tin vận hành của doanh nghiệp." />
    {dirty && <p className="settings-unsaved" role="status">Có thay đổi chưa lưu</p>}
    <div className="settings-grid" onChangeCapture={()=>{if(tab!=='backup' && tab!=='recovery' && tab!=='bot' && tab!=='ai')setDirty(true)}}>
      <section className="panel settings-nav">
        <button aria-pressed={tab === 'woo'} className={tab === 'woo' ? 'is-active' : ''} onClick={() => switchSection('woo')}><Store /> WooCommerce</button>
        <button aria-pressed={tab === 'company'} className={tab === 'company' ? 'is-active' : ''} onClick={() => switchSection('company')}><KeyRound /> Thông tin công ty</button>
        <button aria-pressed={tab === 'appearance'} className={tab === 'appearance' ? 'is-active' : ''} onClick={() => switchSection('appearance')}><Palette /> Giao diện</button>
        <button aria-pressed={tab === 'invoice'} className={tab === 'invoice' ? 'is-active' : ''} onClick={() => switchSection('invoice')}><ReceiptText /> Hóa đơn</button>
        <button aria-pressed={tab === 'print'} className={tab === 'print' ? 'is-active' : ''} onClick={() => switchSection('print')}><Printer /> Máy in</button>
        <button aria-pressed={tab === 'zalo'} className={tab === 'zalo' ? 'is-active' : ''} onClick={() => switchSection('zalo')}><MessageCircle /> Zalo OA</button>
        {user?.roles.includes('Administrator') && <button aria-pressed={tab === 'ai'} className={tab === 'ai' ? 'is-active' : ''} onClick={() => switchSection('ai')}><MessageCircle /> MTL AI Assistant</button>}
        {user?.roles.includes('Administrator') && <button aria-pressed={tab === 'bot'} className={tab === 'bot' ? 'is-active' : ''} onClick={() => switchSection('bot')}><MessageCircle /> Zalo Bot</button>}
        <button aria-pressed={tab === 'google'} className={tab === 'google' ? 'is-active' : ''} onClick={() => switchSection('google')}><ContactRound /> Danh bạ Google</button>
        {user?.roles.includes('Administrator') && <button aria-pressed={tab==='backup'} className={tab==='backup'?'is-active':''} onClick={()=>switchSection('backup')}><ShieldCheck/> Sao lưu dữ liệu</button>}
        {user?.roles.includes('Administrator') && <button aria-pressed={tab === 'recovery'} className={tab === 'recovery' ? 'is-active' : ''} onClick={() => switchSection('recovery')}><ShieldCheck /> Khôi phục an toàn</button>}
      </section>
      {tab==='backup' ? user?.roles.includes('Administrator') && <BackupPanel/> : tab === 'ai' ? user?.roles.includes('Administrator') && <VoiceSettings dirty={setDirty}/> : tab === 'bot' ? (user?.roles.includes('Administrator') ? <StaffBotPanel company={user.companyId} dirty={setDirty}/> : <p>Chỉ quản trị viên được cấu hình Zalo Bot.</p>) : tab === 'print' ? <PrintSettings onSaved={()=>setDirty(false)} /> : tab === 'appearance' ? <AppearanceSettings /> : tab === 'woo' ? <WooSettingsForm onSaved={()=>setDirty(false)} /> : tab === 'company' ? <CompanySettingsForm onSaved={()=>setDirty(false)} /> : tab === 'invoice' ? <InvoiceSettingsForm onSaved={()=>setDirty(false)} /> : tab === 'zalo' ? <ZaloSettings onSaved={()=>setDirty(false)} /> : tab === 'google' ? <GoogleContactsSettings onSaved={()=>setDirty(false)} /> : <RecoverySettingsForm />}
    </div>
  </>
}

function RecoverySettingsForm() {
  const [confirmOpen, setConfirmOpen] = useState(false)
  const [reason, setReason] = useState('')
  const [confirmation, setConfirmation] = useState('')
  const query = useQuery({
    queryKey: ['system-recovery-status'],
    queryFn: () => api.get<RecoveryStatus>('/api/system-recovery/status'),
    refetchInterval: (state) => {
      const operation = state.state.data?.lastOperation
      return operation && ['Pending', 'BackingUp', 'Switching'].includes(operation.state) ? 3000 : 15000
    },
  })
  const mutation = useMutation({
    mutationFn: () => api.post('/api/system-recovery/rollback', {
      releaseId: query.data?.target?.releaseId,
      reason,
      confirmation,
    }),
    onSuccess: () => {
      setConfirmOpen(false)
      setReason('')
      setConfirmation('')
      void query.refetch()
    },
  })
  const status = query.data
  const target = status?.target
  const operationRunning = status?.lastOperation && ['Pending', 'BackingUp', 'Switching'].includes(status.lastOperation.state)
  const requiredConfirmation = target ? `QUAY VE ${target.releaseId}` : ''
  const canExecute = Boolean(status?.executionEnabled && status.preflight.compatible && target && !operationRunning)

  return <section className="panel settings-form recovery-settings-form">
    <div className="panel-heading"><div><span className="eyebrow">SYSTEM RECOVERY</span><h2>Khôi phục phiên bản an toàn</h2><p>Quay API và Web về image GitHub bất biến; database luôn được giữ nguyên.</p></div><ShieldCheck size={30} /></div>
    {query.isError && <div className="form-alert">{query.error.message}</div>}
    {mutation.isError && <div className="form-alert">{mutation.error.message}</div>}
    {mutation.isSuccess && <div className="form-success">Yêu cầu đã được Recovery Agent tiếp nhận. Hệ thống đang tự kiểm tra và theo dõi health.</div>}
    {status && <>
      <div className={`recovery-guard ${status.preflight.compatible ? 'is-safe' : 'is-blocked'}`}>
        {status.preflight.compatible ? <CheckCircle2 size={22} /> : <AlertTriangle size={22} />}
        <div><strong>{status.preflight.compatible ? 'Đủ điều kiện quay về code an toàn' : 'Đang chặn thao tác quay lui'}</strong><span>{status.executionEnabled ? 'Recovery Agent đã được mở khóa trên máy chủ.' : 'Recovery Agent đang khóa thao tác thật theo mặc định.'}</span></div>
      </div>

      {target && <div className="recovery-release-card">
        <div><span>Phiên bản an toàn đã xác minh</span><h3>{target.displayName}</h3><code>{target.commitSha}</code></div>
        <div className="recovery-release-links"><a href={`https://github.com/quangthai87vn/MTL-V2/commit/${target.commitSha}`} target="_blank" rel="noreferrer">Xem commit <ExternalLink size={14} /></a><a href={target.ciRunUrl} target="_blank" rel="noreferrer">CI đã chạy <ExternalLink size={14} /></a></div>
        <dl>
          <div><dt>Image tag</dt><dd>{target.imageTag}</dd></div>
          <div><dt>API digest</dt><dd>{shortDigest(target.apiManifestDigest)}</dd></div>
          <div><dt>Web digest</dt><dd>{shortDigest(target.webManifestDigest)}</dd></div>
          <div><dt>API runtime (amd64)</dt><dd>{shortDigest(target.apiRuntimeDigest)}</dd></div>
          <div><dt>Web runtime (amd64)</dt><dd>{shortDigest(target.webRuntimeDigest)}</dd></div>
          <div><dt>Migration tối đa đã thử</dt><dd>{target.maximumTestedDatabaseMigration}</dd></div>
        </dl>
        <p>{target.notes}</p>
      </div>}

      <div className="recovery-check-grid">
        <article><DatabaseBackup size={20} /><div><span>Database hiện tại</span><strong>{status.preflight.latestDatabaseMigration ?? 'Không đọc được'}</strong></div></article>
        <article><ShieldCheck size={20} /><div><span>Giao dịch Core mới</span><strong>{status.preflight.canonicalWriterRecordCount}</strong></div></article>
        <article><DatabaseBackup size={20} /><div><span>Backup gần nhất</span><strong>{fileName(status.preflight.latestBackupFile) ?? 'Chưa có'}</strong></div></article>
      </div>

      {(status.preflight.blockers.length > 0 || status.preflight.checks.length > 0) && <div className="recovery-check-list">
        {status.preflight.blockers.map((item) => <div className="is-blocker" key={item}><AlertTriangle size={16} /> {item}</div>)}
        {status.preflight.checks.map((item) => <div key={item}><CheckCircle2 size={16} /> {item}</div>)}
      </div>}

      {status.lastOperation && <div className={`recovery-operation is-${status.lastOperation.state.toLowerCase()}`}>
        <div><RefreshCw size={18} className={operationRunning ? 'spin' : ''} /><strong>{operationLabel(status.lastOperation.state)}</strong></div>
        <p>{status.lastOperation.message}</p>
        <small>{new Date(status.lastOperation.requestedAtUtc).toLocaleString('vi-VN')} · {status.lastOperation.requestedBy}</small>
      </div>}

      <div className="recovery-warning"><AlertTriangle size={18} /><p><strong>Nút này không restore hoặc hạ migration database.</strong> Trước khi chuyển image, hệ thống tạo một bản dump PostgreSQL. Nếu health check thất bại, API/Web được trả lại đúng image đang chạy trước thao tác.</p></div>
      <div className="modal-actions"><button type="button" className="secondary-button" onClick={() => void query.refetch()} disabled={query.isFetching}><RefreshCw size={17} className={query.isFetching ? 'spin' : ''} /> Kiểm tra lại</button><button type="button" className="danger-button" onClick={() => setConfirmOpen(true)} disabled={!canExecute}><RotateCcw size={17} /> Quay về bản an toàn</button></div>
    </>}

    {confirmOpen && target && <div className="modal-backdrop" role="presentation" onMouseDown={(event) => { if (event.target === event.currentTarget) setConfirmOpen(false) }}>
      <form className="modal-card recovery-confirm-dialog" onSubmit={(event) => { event.preventDefault(); mutation.mutate() }}>
        <div className="modal-head"><div><span className="eyebrow">XÁC NHẬN KHẨN CẤP</span><h2>Quay về {target.displayName}</h2></div><button className="icon-button" type="button" onClick={() => setConfirmOpen(false)} aria-label="Đóng"><X size={20} /></button></div>
        <div className="form-warning">Thao tác sẽ restart API và Web. Database không bị restore, xóa hoặc hạ migration.</div>
        <div className="form-stack">
          <label><span>Lý do quay lui *</span><textarea value={reason} onChange={(event) => setReason(event.target.value)} rows={4} placeholder="Mô tả lỗi hoặc sai lệch cần tránh (ít nhất 20 ký tự)…" required /></label>
          <label><span>Nhập chính xác để xác nhận *</span><code className="recovery-confirm-code">{requiredConfirmation}</code><input value={confirmation} onChange={(event) => setConfirmation(event.target.value)} autoComplete="off" required /></label>
        </div>
        <div className="modal-actions"><button type="button" className="secondary-button" onClick={() => setConfirmOpen(false)}>Hủy</button><button className="danger-button" disabled={mutation.isPending || reason.trim().length < 20 || confirmation.trim() !== requiredConfirmation}><RotateCcw size={17} /> {mutation.isPending ? 'Đang gửi…' : 'Xác nhận quay về'}</button></div>
      </form>
    </div>}
  </section>
}

function shortDigest(value: string) {
  return value.length > 28 ? `${value.slice(0, 19)}…${value.slice(-8)}` : value
}

function fileName(value?: string) {
  return value?.split(/[\\/]/).pop()
}

function operationLabel(state: NonNullable<RecoveryStatus['lastOperation']>['state']) {
  if (state === 'Pending') return 'Đang chờ thực thi'
  if (state === 'BackingUp') return 'Đang sao lưu database'
  if (state === 'Switching') return 'Đang chuyển phiên bản'
  if (state === 'Succeeded') return 'Khôi phục thành công'
  return 'Khôi phục thất bại'
}

function InvoiceSettingsForm({onSaved}: {onSaved: () => void}) {
  const queryClient = useQueryClient()
  const query = useQuery({ queryKey: ['invoice-settings'], queryFn: () => api.get<InvoiceSettings>('/api/settings/invoice') })
  const [days, setDays] = useState<number | null>(null)
  const effectiveDays = days ?? query.data?.defaultRepairTurnaroundDays ?? 5
  const mutation = useMutation({
    mutationFn: () => api.put<InvoiceSettings>('/api/settings/invoice', { defaultRepairTurnaroundDays: effectiveDays }),
    onSuccess: (saved) => {
      onSaved()
      setDays(saved.defaultRepairTurnaroundDays)
      void queryClient.invalidateQueries({ queryKey: ['invoice-settings'] })
    },
  })

  function submit(event: FormEvent) {
    event.preventDefault()
    mutation.mutate()
  }

  return <form className="panel settings-form invoice-settings-form" onSubmit={submit}>
    <div className="panel-heading"><div><span className="eyebrow">CẤU HÌNH HÓA ĐƠN</span><h2>Hóa đơn & sửa chữa</h2><p>Thiết lập thời gian hẹn trả mặc định cho phiếu tiếp nhận sửa chữa.</p></div><CalendarClock size={30} /></div>
    {(query.isError || mutation.isError) && <div className="form-alert">{(query.error ?? mutation.error)?.message}</div>}
    {mutation.isSuccess && <div className="form-success">Đã lưu cấu hình hóa đơn.</div>}
    <div className="invoice-setting-card">
      <label><span>Số ngày dự kiến trả máy sau khi tiếp nhận *</span><input type="number" min={1} max={90} step={1} value={effectiveDays} onChange={(event) => setDays(Math.min(90, Math.max(1, Number(event.target.value) || 1)))} required /></label>
      <div><CalendarClock size={20} /><span>Ví dụ: tiếp nhận ngày 21/11/2026 thì hệ thống tự hẹn trả ngày <strong>{new Date(2026, 10, 21 + effectiveDays).toLocaleDateString('vi-VN')}</strong>.</span></div>
    </div>
    <div className="modal-actions"><button className="primary-button" disabled={mutation.isPending || query.isLoading}><Save size={17} /> {mutation.isPending ? 'Đang lưu…' : 'Lưu cấu hình hóa đơn'}</button></div>
  </form>
}

function WooSettingsForm({onSaved}: {onSaved: () => void}) {
  const queryClient = useQueryClient()
  const query = useQuery({ queryKey: ['woo-config'], queryFn: () => api.get<WooConfiguration>('/api/integrations/woocommerce/configuration') })
  const [baseUrl, setBaseUrl] = useState<string | null>(null)
  const [consumerKey, setConsumerKey] = useState('')
  const [consumerSecret, setConsumerSecret] = useState('')
  const [webhookSecret, setWebhookSecret] = useState('')
  const [isEnabled, setIsEnabled] = useState<boolean | null>(null)
  const effectiveBaseUrl = baseUrl ?? query.data?.baseUrl ?? 'https://mytholaptop.vn'
  const effectiveIsEnabled = isEnabled ?? query.data?.isEnabled ?? true
  const credentialsNeedReset = query.data?.hasCredentials === true && query.data.credentialsReadable === false
  const saveMutation = useMutation({ mutationFn: () => api.put<WooConfiguration>('/api/integrations/woocommerce/configuration', { baseUrl: effectiveBaseUrl, consumerKey: consumerKey || null, consumerSecret: consumerSecret || null, webhookSecret: webhookSecret || null, isEnabled: effectiveIsEnabled }), onSuccess: () => { onSaved(); setConsumerKey(''); setConsumerSecret(''); setWebhookSecret(''); setBaseUrl(null); setIsEnabled(null); void queryClient.invalidateQueries({ queryKey: ['woo-config'] }) } })
  const testMutation = useMutation({ mutationFn: () => api.post('/api/integrations/woocommerce/test') })
  function submit(event: FormEvent) { event.preventDefault(); saveMutation.mutate() }

  return <form className="panel settings-form" onSubmit={submit}>
    <div className="panel-heading"><div><span className="eyebrow">TÍCH HỢP WEBSITE</span><h2>WooCommerce</h2><button type="button" className="secondary-button" onClick={()=>openWoo()}>Lịch sử đồng bộ</button><p>Credential được mã hóa trước khi lưu vào PostgreSQL.</p></div>{query.data?.credentialsReadable ? <span className="status-badge success"><CheckCircle2 size={14} /> Đã cấu hình</span> : credentialsNeedReset ? <span className="status-badge warning"><AlertTriangle size={14} /> Cần nhập lại khóa</span> : null}</div>
    {(saveMutation.isError || testMutation.isError) && <div className="form-alert">{(saveMutation.error ?? testMutation.error)?.message}</div>}
    {credentialsNeedReset && <div className="form-alert">Bộ khóa bảo mật trên máy chủ không khớp với database. Hãy nhập lại đầy đủ Consumer Key và Consumer Secret, hoặc khôi phục bộ khóa Data Protection đã dùng khi xuất database.</div>}
    {query.data?.hasWebhookSecret && !query.data.webhookSecretReadable && <div className="form-alert">Webhook Secret hiện tại cũng không thể giải mã. Hãy nhập lại nếu website đang dùng webhook thời gian thực.</div>}
    {(saveMutation.isSuccess || testMutation.isSuccess) && <div className="form-success">Thao tác thành công.</div>}
    <div className="form-stack">
      <label><span>Website URL</span><input value={effectiveBaseUrl} onChange={(event) => setBaseUrl(event.target.value)} type="url" required /></label>
      <div className="form-grid"><label><span>Consumer Key</span><input value={consumerKey} onChange={(event) => setConsumerKey(event.target.value)} type="password" placeholder={query.data?.credentialsReadable ? 'Để trống nếu không đổi' : 'Nhập lại ck_…'} required={query.data ? !query.data.credentialsReadable : false} /></label><label><span>Consumer Secret</span><input value={consumerSecret} onChange={(event) => setConsumerSecret(event.target.value)} type="password" placeholder={query.data?.credentialsReadable ? 'Để trống nếu không đổi' : 'Nhập lại cs_…'} required={query.data ? !query.data.credentialsReadable : false} /></label></div>
      <label><span>Webhook Secret</span><input value={webhookSecret} onChange={(event) => setWebhookSecret(event.target.value)} type="password" placeholder={query.data?.hasWebhookSecret ? 'Để trống nếu không đổi' : 'Chỉ cần khi dùng webhook thời gian thực'} /></label>
      <label className="toggle-row"><span><strong>Bật đồng bộ WooCommerce</strong><small>Cho phép hệ thống đọc và cập nhật sản phẩm website.</small></span><input type="checkbox" checked={effectiveIsEnabled} onChange={(event) => setIsEnabled(event.target.checked)} /></label>
    </div>
    {query.data?.lastSuccessfulSyncAtUtc && <p className="last-sync">Đồng bộ thành công gần nhất: {new Date(query.data.lastSuccessfulSyncAtUtc).toLocaleString('vi-VN')}</p>}
    <div className="modal-actions"><button type="button" className="secondary-button" onClick={() => testMutation.mutate()} disabled={!query.data?.credentialsReadable || testMutation.isPending}><RefreshCw size={17} /> Kiểm tra kết nối</button><button className="primary-button" disabled={saveMutation.isPending}><Save size={17} /> {saveMutation.isPending ? 'Đang lưu…' : 'Lưu cấu hình'}</button></div>
  </form>
}

function CompanySettingsForm({onSaved}: {onSaved: () => void}) {
  const { user } = useAuth()
  const queryClient = useQueryClient()
  const fileRef = useRef<HTMLInputElement>(null)
  const query = useQuery({ queryKey: ['company-settings'], queryFn: () => api.get<CompanySettings>('/api/settings/company') })
  const [draft, setDraft] = useState<CompanySettings>({ name: '' })
  const [fileError, setFileError] = useState('')
  /* eslint-disable react-hooks/set-state-in-effect -- initialize the company form from persisted settings */
  useEffect(() => { if (query.data) setDraft(query.data) }, [query.data])
  /* eslint-enable react-hooks/set-state-in-effect */
  const mutation = useMutation({
    mutationFn: () => api.put<CompanySettings>('/api/settings/company', draft),
    onSuccess: async (saved) => {
      onSaved()
      setDraft(saved)
      const key = ['branding', user?.companyId]
      await queryClient.cancelQueries({ queryKey: key })
      queryClient.setQueryData(key, { logoDataUrl: saved.logoDataUrl })
      void queryClient.invalidateQueries({ queryKey: ['company-settings'] })
    },
  })
  function change(field: keyof CompanySettings, value: string) { setDraft((current) => ({ ...current, [field]: value })) }
  function uploadLogo(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0]
    if (!file) return
    setFileError('')
    if (!file.type.startsWith('image/')) { setFileError('Vui lòng chọn tập tin hình ảnh.'); return }
    if (file.size > 2 * 1024 * 1024) { setFileError('Logo không được lớn hơn 2 MB.'); return }
    const reader = new FileReader()
    reader.onload = () => setDraft((current) => ({ ...current, logoDataUrl: String(reader.result) }))
    reader.readAsDataURL(file)
  }
  function submit(event: FormEvent) { event.preventDefault(); mutation.mutate() }

  return <form className="panel settings-form company-settings-form" onSubmit={submit}>
    <div className="panel-heading"><div><span className="eyebrow">THÔNG TIN XUẤT HÓA ĐƠN</span><h2>Thông tin công ty</h2><p>Các thông tin này được tự động đưa lên hóa đơn A4 và bill 80mm.</p></div><Building2 size={30} /></div>
    {(query.isError || mutation.isError || fileError) && <div className="form-alert">{fileError || (query.error ?? mutation.error)?.message}</div>}
    {mutation.isSuccess && <div className="form-success">Đã lưu thông tin công ty.</div>}
    <div className="company-settings-layout">
      <div className="form-stack">
        <label><span>Tên công ty *</span><input value={draft.name} onChange={(event) => change('name', event.target.value)} required /></label>
        <div className="form-grid"><label><span>Số điện thoại</span><input value={draft.phone ?? ''} onChange={(event) => change('phone', event.target.value)} /></label><label><span>Email</span><input type="email" value={draft.email ?? ''} onChange={(event) => change('email', event.target.value)} /></label></div>
        <label><span>Địa chỉ</span><input value={draft.address ?? ''} onChange={(event) => change('address', event.target.value)} /></label>
        <div className="form-grid"><label><span>Mã số thuế</span><input value={draft.taxCode ?? ''} onChange={(event) => change('taxCode', event.target.value)} /></label><label><span>Website</span><input value={draft.website ?? ''} onChange={(event) => change('website', event.target.value)} placeholder="https://mytholaptop.vn" /></label></div>
      </div>
      <aside className="company-logo-card">
        <span>Logo công ty</span>
        <div className="company-logo-preview">{draft.logoDataUrl ? <img src={draft.logoDataUrl} alt="Logo công ty" /> : <ImagePlus size={38} />}</div>
        <input ref={fileRef} type="file" accept="image/*" onChange={uploadLogo} disabled={query.isLoading} hidden />
        <button type="button" className="secondary-button" disabled={query.isLoading} onClick={() => fileRef.current?.click()}><Upload size={17} /> Chọn logo</button>
        {draft.logoDataUrl && <button type="button" className="text-button danger" onClick={() => setDraft((current) => ({ ...current, logoDataUrl: undefined }))}>Xóa logo</button>}
        <small>PNG/JPG/WebP, tối đa 2 MB. Logo cũng hiển thị ở menu và trên tab trình duyệt sau khi đăng nhập.</small>
      </aside>
    </div>
    <div className="modal-actions"><button className="primary-button" disabled={mutation.isPending || query.isLoading}><Save size={17} /> {mutation.isPending ? 'Đang lưu…' : 'Lưu thông tin công ty'}</button></div>
  </form>
}
