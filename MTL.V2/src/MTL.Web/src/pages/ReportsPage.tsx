import { Link } from 'react-router-dom'
import { ExecutiveReport } from '../components/ExecutiveReport'
import '../executive.css'
import { currency, formatDateTime } from '../lib/displayFormat'
import { ReportOutput, ReportPanels, ReportPager, type Panel } from '../components/ReportPanels'
import { useAuth } from '../auth/AuthProvider'
import {
  Banknote,
  BarChart3,
  CalendarDays,
  ChevronDown,
  CircleDollarSign,
  Clock3,
  FileText,
  Landmark,
  ReceiptText,
  RotateCcw,
  Settings2,
  TrendingDown,
  TrendingUp,
  WalletCards,
} from 'lucide-react'
import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { PageHeader } from '../components/PageHeader'
import { api } from '../lib/api'
import type { RevenueReport, RevenueReportFilterOptions } from '../types'

type GroupBy = 'day' | 'month' | 'year'
const sections = {overview:'Tổng quan',sales:'Bán hàng',repairs:'Sửa chữa',trade:'Thu hàng',finance:'Dòng tiền',debt:'Công nợ',inventory:'Kho hàng',staff:'Nhân viên',customers:'Khách hàng',closing:'Đối soát'}
type Section = keyof typeof sections
type Preset = 'yesterday' | 'last-month' | 'quarter' | 'today' | 'seven-days' | 'month' | 'year' | 'custom'

const number = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 })
const percent = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 1 })

export function ReportsPage({mobile=false}:{mobile?:boolean}={}) {
  const {user,hasPermission}=useAuth()
  const admin=!!user?.roles.includes('Administrator')
  const scope=[user?.companyId,user?.id,admin,user?.permissions]
  const [section,select]=useState<Section>('overview')
  const [cycle,setCycle]=useState('')
  const months=section==='customers' && hasPermission('customers.read') && hasPermission('sales.read') ? cycle : ''
  const [analysis,setAnalysis]=useState(false)
  const overview=section==='overview' && analysis
  const executive=section==='overview' && !analysis
  const groups=(Object.keys(sections) as Section[]).filter(k=>admin||!['finance','closing','trade','debt'].includes(k))
  function switchGroup(next:Section){
    select(next)
    setAnalysis(false)
    setShowFilters(false)
    if(next==='closing')applyPreset('today')
  }
  const [compare,setCompare]=useState('previous')
  const [position,setPosition]=useState({filter:'',page:1})
  const initialRange = getPresetRange('today')
  const [fromDate, setFromDate] = useState(initialRange.from)
  const [toDate, setToDate] = useState(initialRange.to)
  const [groupBy, setGroupBy] = useState<GroupBy>('day')
  const [preset, setPreset] = useState<Preset>('today')
  const [type, setType] = useState('')
  const [paymentSource, setPaymentSource] = useState('')
  const [paymentAccountId, setPaymentAccountId] = useState('')
  const [createdByUserId, setCreatedByUserId] = useState('')
  const [showFilters, setShowFilters] = useState(false)

  const filterOptionsQuery = useQuery({
    queryKey: ['revenue-report-filter-options',...scope],gcTime:0, enabled:overview,
    queryFn: () => api.get<RevenueReportFilterOptions>('/api/reports/filter-options'),
  })
  const queryString = useMemo(() => {
    const params = new URLSearchParams({ from: fromDate, to: toDate, groupBy })
    if (type) params.set('type', type)
    if (paymentSource) params.set('paymentSource', paymentSource)
    if (paymentAccountId) params.set('paymentAccountId', paymentAccountId)
    if (createdByUserId) params.set('createdByUserId', createdByUserId)
    return params.toString()
  }, [fromDate, toDate, groupBy, type, paymentSource, paymentAccountId, createdByUserId])
  const valid=!!fromDate&&!!toDate&&fromDate<=toDate&&(!executive||toDate<=getPresetRange("today").to)
  const filter=queryString+'&compare='+compare
  const page=position.filter===filter?position.page:1
  const size=25
  const account=filterOptionsQuery.data?.paymentAccounts.find(a=>a.id===paymentAccountId)
  const criteria=[type==='Sale'?'Bán hàng':type?'Sửa chữa':'',paymentSource==='bank'?'Chuyển khoản':paymentSource==='cash'?'Tiền mặt':paymentSource?'Hỗn hợp':'',
    account?.name,filterOptionsQuery.data?.creators.find(c=>c.id===createdByUserId)?.name,
    paymentSource||paymentAccountId?'Bàn giao theo phiếu có nguồn · Thu theo lần nhận':''].filter(Boolean).join(' · ')
  const title=sections[section]+' · '+fromDate.split('-').reverse().join('/')+' – '+toDate.split('-').reverse().join('/')
    +(overview&&criteria?' · '+criteria:'')+(months?' · Bảo dưỡng '+months+' tháng':'')
  const panelQuery=useQuery({queryKey:['report-panel',section,...scope,fromDate,toDate,months],
    queryFn:({signal})=>api.get<Panel>('/api/reports/panel/'+section+'?from='+fromDate+'&to='+toDate+(months?'&maintenanceMonths='+months:''), signal),
    enabled:section!=='overview'&&valid,gcTime:0,refetchOnMount:'always',refetchOnWindowFocus:true})
  const reportQuery = useQuery({
    queryKey: ['revenue-report', ...scope, filter,page],
    queryFn: ({ signal }) => api.get<RevenueReport>(`/api/reports/revenue?${filter}&page=${page}&pageSize=${size}`, signal),
    enabled: overview&&valid,gcTime:0,refetchOnMount:'always',refetchOnWindowFocus:true,
  })

  const report = reportQuery.data
  const activeFilterCount = [type, paymentSource, paymentAccountId, createdByUserId].filter(Boolean).length

  function applyPreset(nextPreset: Exclude<Preset, 'custom'>) {
    const next = getPresetRange(nextPreset)
    setFromDate(next.from)
    setToDate(next.to)
    setPreset(nextPreset)
    setGroupBy(nextPreset === 'year' ? 'month' : 'day')
  }

  function resetAdvancedFilters() {
    setType('')
    setPaymentSource('')
    setPaymentAccountId('')
    setCreatedByUserId('')
  }

  function drillIntoPeriod(item: RevenueReport['timeline'][number]) {
    setFromDate(item.from)
    setToDate(item.to)
    setPreset('custom')
    if (groupBy === 'year') setGroupBy('month')
    else if (groupBy === 'month') setGroupBy('day')
  }

  function selectBanking(accountId?: string) {
    if (!accountId) return
    setPaymentAccountId(accountId)
    setPaymentSource('bank')
    setShowFilters(true)
  }

  async function exportOverview():Promise<Panel>{
    if(!report) throw new Error('Chưa có báo cáo')
    const invoices:RevenueReport['invoices']=[]
    for(let i=1;i===1||invoices.length<report.summary.invoiceCount;i++){
      const part=await api.get<RevenueReport>('/api/reports/revenue?'+filter+'&page='+i+'&pageSize=500')
      if(part.summary.invoiceCount!==report.summary.invoiceCount||part.summary.invoiceRevenue!==report.summary.invoiceRevenue||(!part.invoices.length&&part.summary.invoiceCount))throw new Error('Dữ liệu vừa thay đổi, hãy tải lại trước khi xuất.')
      invoices.push(...part.invoices)
    }
    if(new Set(invoices.map(x=>x.id)).size!==invoices.length)throw new Error('Danh sách vừa thay đổi, hãy tải lại trước khi xuất.')
    const m=report.summary
    return {metrics:[{label:'Doanh thu',value:m.invoiceRevenue,unit:'₫'},{label:'Thực thu',value:m.collectedAmount,unit:'₫'},
      {label:'Dư tạm tính mọi kỳ',value:m.outstandingAmount,unit:'₫'},{label:'Số hóa đơn',value:m.invoiceCount,unit:'phiếu'}],
      sheets:[
        {title:'Theo thời gian',columns:['Kỳ','Doanh thu','Thực thu','Tiền mặt','Chuyển khoản','Dự kiến'],rows:report.timeline.map(x=>[x.label,x.invoiceRevenue,x.collectedAmount,x.cashAmount,x.bankAmount,x.scheduledAmount])},
        {title:'Ngân hàng',columns:['Tài khoản','Ngân hàng','Thực thu','Dự kiến'],rows:report.banking.map(x=>[x.name,x.bankName,x.actualAmount,x.scheduledAmount])},
        {title:'Hóa đơn',columns:['Ngày lập','Hóa đơn','Khách hàng','Nguồn tiền','Tổng tiền','Đã thu lũy kế','Còn lại','Người lập'],rows:invoices.map(x=>[formatDateTime(x.invoiceDateUtc),x.number,x.customerName,x.paymentSource,x.totalAmount,x.collectedAmount,x.outstandingAmount,x.createdByName])}
      ]}
  }
  const error = executive ? null : overview ? reportQuery.error ?? filterOptionsQuery.error : panelQuery.error

  return (
    <div className="reports-page">
      <div className="rp-top er-heading">
        {mobile ? <><div><strong>{sections[section].toUpperCase()}</strong><small>{fromDate.split('-').reverse().join('/')}{fromDate!==toDate&&' – '+toDate.split('-').reverse().join('/')}</small></div>
          <select aria-label="Nhóm báo cáo" value={section} onChange={e=>switchGroup(e.target.value as Section)}>
            {groups.map(k=><option key={k} value={k}>{sections[k]}</option>)}
          </select></> : <PageHeader eyebrow="MỸ THO LAPTOP" description="Theo giờ Việt Nam" title="Báo cáo điều hành" />}
        {overview&&report&&<ReportOutput title={title} load={exportOverview}/>}</div>
      {!mobile&&<nav className="rp-tabs" aria-label="Nhóm báo cáo">{groups.map(key=>
        <button key={key} aria-pressed={section===key} onClick={()=>switchGroup(key)}>{sections[key]}</button>)}</nav>}
      {section==='overview'&&!mobile&&<button className="er-link" onClick={()=>{setAnalysis(!analysis);setShowFilters(!analysis)}}>{analysis?'← Trở về điều hành':'Phân tích theo kỳ và lọc nâng cao →'}</button>}
      {!valid&&<div className="form-alert" role="alert">Kiểm tra lại khoảng ngày. Tổng quan điều hành chỉ xem đến hôm nay.</div>}
      {error && <div className="form-alert" role="alert">{error.message}</div>}

      <section className="panel report-control-panel">
        <div className="report-control-top">
          <div className="report-presets" aria-label="Khoảng thời gian nhanh">
            <button type="button" className={preset === 'today' ? 'is-active' : ''} onClick={() => applyPreset('today')}>Hôm nay</button>
            <button type="button" className={preset === 'yesterday' ? 'is-active' : ''} onClick={() => applyPreset('yesterday')}>Hôm qua</button>
            <button type="button" className={preset === 'seven-days' ? 'is-active' : ''} onClick={() => applyPreset('seven-days')}>7 ngày</button>
            <button type="button" className={preset === 'month' ? 'is-active' : ''} onClick={() => applyPreset('month')}>Tháng này</button>
            {!mobile&&<><button type="button" className={preset === 'last-month' ? 'is-active' : ''} onClick={() => applyPreset('last-month')}>Tháng trước</button>
            <button type="button" className={preset === 'quarter' ? 'is-active' : ''} onClick={() => applyPreset('quarter')}>Quý này</button>
            <button type="button" className={preset === 'year' ? 'is-active' : ''} onClick={() => applyPreset('year')}>Năm nay</button>
            <button type="button" className={preset === 'custom' ? 'is-active' : ''} onClick={() => {setPreset('custom');setShowFilters(true)}}>Tùy chọn</button></>}
          </div>
          <div className="report-control-actions">
            {overview&&<><select aria-label="Kỳ so sánh" value={compare} onChange={e=>setCompare(e.target.value)}><option value="previous">So với kỳ trước</option><option value="year">Cùng kỳ năm trước</option></select><div className="report-grouping" aria-label="Cấp thời gian">
              {(['day', 'month', 'year'] as GroupBy[]).map((value) => (
                <button key={value} type="button" className={groupBy === value ? 'is-active' : ''} aria-pressed={groupBy === value} onClick={() => setGroupBy(value)}>
                  {value === 'day' ? 'Ngày' : value === 'month' ? 'Tháng' : 'Năm'}
                </button>
              ))}
            </div></>}
            <button type="button" className={`secondary-button report-filter-toggle ${showFilters ? 'is-open' : ''}`} onClick={() => setShowFilters((value) => !value)} aria-expanded={showFilters} aria-controls="report-filter-panel" aria-label="Bộ lọc">
              <Settings2 size={16} /> {!mobile&&'Bộ lọc'} {overview && activeFilterCount > 0 && <b>{activeFilterCount}</b>} <ChevronDown size={15} />
            </button>
          </div>
        </div>

            {section==='customers'&&hasPermission('customers.read')&&hasPermission('sales.read')&&
              <select className="rp-cycle" aria-label="Chu kỳ nhắc bảo dưỡng" value={cycle} onChange={e=>setCycle(e.target.value)}>
                <option value="">Nhắc bảo dưỡng</option>
                {[1,3,6,9,12,18,24,36].map(m=><option key={m} value={m}>Mỗi {m} tháng</option>)}
              </select>}
        {showFilters && <div className="report-filter-panel" id="report-filter-panel">
          <div className="report-filter-head">
            <div><strong>Điều kiện báo cáo</strong><span>{overview?'Doanh thu theo ngày bàn giao, thực thu theo ngày nhận tiền. Công nợ là số còn thiếu hiện tại trên mọi kỳ.':'Theo giờ Việt Nam. Số tồn kho và máy đang xử lý phản ánh hiện trạng.'}</span></div>
            {overview && activeFilterCount > 0 && <button type="button" onClick={resetAdvancedFilters}><RotateCcw size={14} /> Đặt lại bộ lọc</button>}
          </div>
          <div className="report-filter-grid">
            <label><span>Từ ngày</span><input type="date" value={fromDate} max={toDate} onChange={(event) => { setFromDate(event.target.value); setPreset('custom') }} /></label>
            <label><span>Đến ngày</span><input type="date" value={toDate} min={fromDate} onChange={(event) => { setToDate(event.target.value); setPreset('custom') }} /></label>
            {overview&&<><label><span>Nghiệp vụ</span><div className="report-select"><select value={type} onChange={(event) => setType(event.target.value)}><option value="">Tất cả nghiệp vụ</option><option value="Sale">Bán sản phẩm</option><option value="Repair">Sửa chữa</option></select><ChevronDown size={15} /></div></label>
            <label><span>Nguồn tiền</span><div className="report-select"><select value={paymentSource} onChange={(event) => { const value = event.target.value; setPaymentSource(value); if (value === 'cash') setPaymentAccountId('') }}><option value="">Tất cả nguồn tiền</option><option value="cash">Có tiền mặt</option><option value="bank">Có chuyển khoản</option><option value="mixed">Tiền mặt + chuyển khoản</option></select><ChevronDown size={15} /></div></label>
            <label><span>Tài khoản banking</span><div className="report-select"><select value={paymentAccountId} onChange={(event) => { setPaymentAccountId(event.target.value); if (event.target.value) setPaymentSource('bank') }}><option value="">Tất cả tài khoản</option>{filterOptionsQuery.data?.paymentAccounts.map((account) => <option key={account.id} value={account.id}>{paymentAccountOptionLabel(account)}</option>)}</select><ChevronDown size={15} /></div></label>
            <label><span>Người lập phiếu</span><div className="report-select"><select value={createdByUserId} onChange={(event) => setCreatedByUserId(event.target.value)}><option value="">Tất cả người lập</option>{filterOptionsQuery.data?.creators.map((creator) => <option key={creator.id} value={creator.id}>{creator.name}</option>)}</select><ChevronDown size={15} /></div></label>
          </>}
          </div>
        </div>}
      </section>

      {overview&&criteria&&<p>{criteria}</p>}
      {valid&&(executive||section==='closing')&&<ExecutiveReport key={title} from={fromDate} to={toDate} closing={section==='closing'} title={title} mobile={mobile}/>}
      {valid&&!executive&&(overview?reportQuery.isLoading:panelQuery.isLoading)&&<p role="status">Đang tổng hợp dữ liệu…</p>}
      {section!=='overview'&&valid&&!panelQuery.error&&panelQuery.data&&<ReportPanels key={JSON.stringify([title,months,scope])} panel={panelQuery.data} title={title} mobile={mobile} closing={section==='closing'}/>}
      {overview&&valid&&report&&<>
      <section className="report-metrics" aria-label="Tổng quan doanh thu">
        <ReportMetric icon={<CircleDollarSign size={21} />} tone="red" label="Giá trị bàn giao" value={currency.format(report?.summary.invoiceRevenue ?? 0)} detail={report.summary.revenueChangePercent==null?'Chưa có kỳ đối chiếu':'Theo phiếu hoàn tất'} delta={report?.summary.revenueChangePercent} />
        <ReportMetric icon={<Banknote size={21} />} tone="green" label="Tiền thực thu" value={currency.format(report?.summary.collectedAmount ?? 0)} detail={report.summary.collectedChangePercent==null?'Chưa có kỳ đối chiếu':'Theo lần nhận của phiếu'} delta={report?.summary.collectedChangePercent} />
        <ReportMetric icon={<Clock3 size={21} />} tone="amber" label="Dư tạm tính mọi kỳ" value={currency.format(report?.summary.outstandingAmount ?? 0)} detail={`Dự kiến về ${currency.format(report?.summary.scheduledAmount ?? 0)}`} />
        <ReportMetric icon={<FileText size={21} />} tone="blue" label="Số hóa đơn" value={number.format(report?.summary.invoiceCount ?? 0)} detail="Phiếu trong kỳ đã chọn" />
        <ReportMetric icon={<ReceiptText size={21} />} tone="ink" label="Trung bình / hóa đơn" value={currency.format(report?.summary.averageInvoiceValue ?? 0)} detail="Giá trị trung bình trong kỳ" />
      </section>

      <section className="panel report-chart-panel report-main-chart">
        <header className="report-panel-head">
          <div><span className="section-kicker">DOANH THU THEO THỜI GIAN</span><h2>{reportRangeTitle(fromDate, toDate, groupBy)}</h2><p>Bấm vào một mốc để xem chi tiết ở cấp thời gian nhỏ hơn.</p></div>
          <div className="report-legend"><span><i className="is-revenue" />Giá trị bàn giao</span><span><i className="is-collected" />Tiền thực thu</span></div>
        </header>
        {reportQuery.isLoading && !report ? <ReportLoading /> : <RevenueTimelineChart data={report?.timeline ?? []} onSelect={drillIntoPeriod} />}
      </section>

      <div className="report-analysis-grid">
        <section className="panel report-chart-panel">
          <header className="report-panel-head">
            <div><span className="section-kicker">CƠ CẤU NGUỒN TIỀN</span><h2>Tiền mặt, chuyển khoản và tiền dự kiến</h2></div>
            <div className="report-legend"><span><i className="is-cash" />Tiền mặt</span><span><i className="is-bank" />Chuyển khoản</span><span><i className="is-scheduled" />Dự kiến</span></div>
          </header>
          <PaymentCompositionChart data={report?.timeline ?? []} />
          <div className="report-source-summary">
            {(report?.paymentSources ?? []).map((source) => <div key={source.key}><div><span>{source.label}</span><strong>{currency.format(source.amount)}</strong></div><div className="report-source-track"><i className={`is-${source.key}`} style={{ width: `${Math.max(0, Math.min(source.share, 100))}%` }} /></div><small>{percent.format(source.share)}% · {number.format(source.transactionCount)} giao dịch</small></div>)}
          </div>
        </section>

        <section className="panel report-chart-panel report-banking-panel">
          <header className="report-panel-head">
            <div><span className="section-kicker">BANKING NHẬN TIỀN</span><h2>Xếp hạng tài khoản</h2><p>Số thực thu, không cộng khoản góp đang dự kiến.</p></div>
            <Landmark size={20} />
          </header>
          <BankingRanking data={report?.banking ?? []} selectedId={paymentAccountId} onSelect={selectBanking} />
        </section>
      </div>

      <section className="panel report-invoice-panel">
        <header className="report-panel-head">
          <div><span className="section-kicker">CHI TIẾT HÓA ĐƠN</span><h2>Hóa đơn bàn giao trong kỳ</h2><p>Chọn mã phiếu để tra cứu trong danh sách hóa đơn.</p></div>
          <span className="report-generated">Cập nhật {report?.generatedAtUtc ? formatDateTime(report.generatedAtUtc) : '—'}</span>
        </header>
        <div className="report-table-wrap">
          <table className="data-table report-table">
            <thead><tr><th>Ngày lập</th><th>Hóa đơn</th><th>Khách hàng</th><th>Nghiệp vụ</th><th>Nguồn tiền</th><th className="money-head">Tổng tiền</th><th className="money-head">Thực thu</th><th className="money-head">Còn lại</th><th>Người lập</th></tr></thead>
            <tbody>
              {report?.invoices.map((invoice) => <tr key={invoice.id}><td className="date-cell">{formatDateTime(invoice.invoiceDateUtc)}</td><td>{hasPermission('sales.read')?<Link to={'/sales?invoice='+encodeURIComponent(invoice.number)}>{invoice.number}</Link>:invoice.number}</td><td>{invoice.customerName}</td><td><span className={`report-type-tag ${invoice.type === 'Repair' ? 'is-repair' : 'is-sale'}`}>{invoice.type === 'Repair' ? 'Sửa chữa' : 'Bán sản phẩm'}</span></td><td>{invoice.paymentSource}</td><td className="money">{currency.format(invoice.totalAmount)}</td><td className="money report-collected-money">{currency.format(invoice.collectedAmount)}</td><td className="money">{currency.format(invoice.outstandingAmount)}</td><td>{invoice.createdByName}</td></tr>)}
              {!reportQuery.isLoading && report?.invoices.length === 0 && <tr><td colSpan={9} className="empty-cell"><BarChart3 size={22} /> Chưa có hóa đơn phù hợp trong khoảng thời gian này.</td></tr>}
            </tbody>
          </table>
        </div>
        <ReportPager page={page} total={report.summary.invoiceCount} size={size} go={n=>setPosition({filter,page:n})}/>
      </section>
      </>}
    </div>
  )
}

function ReportMetric({ icon, tone, label, value, detail, delta }: { icon: React.ReactNode; tone: string; label: string; value: string; detail: string; delta?: number }) {
  return <article><span className={`report-metric-icon ${tone}`}>{icon}</span><div><small>{label}</small><strong className={value.includes('₫')?'money-value':undefined}>{value}</strong><p>{detail}</p></div>{delta != null && <span className={`report-delta ${delta >= 0 ? 'is-up' : 'is-down'}`}>{delta >= 0 ? <TrendingUp size={13} /> : <TrendingDown size={13} />}{delta >= 0 ? '+' : ''}{percent.format(delta)}%</span>}</article>
}

function RevenueTimelineChart({ data, onSelect }: { data: RevenueReport['timeline']; onSelect: (item: RevenueReport['timeline'][number]) => void }) {
  if (data.length === 0) return <ReportEmpty />
  const width = 1040
  const height = 330
  const left = 76
  const right = 22
  const top = 20
  const bottom = 54
  const plotWidth = width - left - right
  const plotHeight = height - top - bottom
  const maximum = Math.max(1, ...data.flatMap((item) => [item.invoiceRevenue, item.collectedAmount]))
  const minimum=Math.min(0,...data.flatMap(i=>[i.invoiceRevenue,i.collectedAmount]))
  const band = plotWidth / data.length
  const barWidth = Math.max(5, Math.min(30, band * .56))
  const y = (value: number) => top + (maximum-value)/(maximum-minimum)*plotHeight
  const labelStep = Math.max(1, Math.ceil(data.length / 12))
  const line = data.map((item, index) => `${index === 0 ? 'M' : 'L'} ${left + band * (index + .5)} ${y(item.collectedAmount)}`).join(' ')

  return <div className="report-svg-wrap"><svg className="report-timeline-chart" viewBox={`0 0 ${width} ${height}`} role="img" aria-label="Biểu đồ doanh thu hóa đơn và tiền thực thu theo thời gian">
    {[0, .25, .5, .75, 1].map((ratio) => { const value = minimum + (maximum-minimum)*ratio; const lineY = y(value); return <g key={ratio}><line x1={left} y1={lineY} x2={width - right} y2={lineY} className="report-grid-line" /><text x={left - 12} y={lineY + 4} textAnchor="end" className="report-axis-label">{formatCompactMoney(value)}</text></g> })}
    {data.map((item, index) => {
      const center = left + band * (index + .5)
      const barHeight = Math.abs(y(0)-y(item.invoiceRevenue))
      return <g key={`${item.from}-${item.to}`} className="report-chart-period" role="button" tabIndex={0} aria-label={`${item.label}: doanh thu ${currency.format(item.invoiceRevenue)}, thực thu ${currency.format(item.collectedAmount)}`} onClick={() => onSelect(item)} onKeyDown={(event) => { if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); onSelect(item) } }}>
        <title>{item.label} · Doanh thu {currency.format(item.invoiceRevenue)} · Thực thu {currency.format(item.collectedAmount)} · {number.format(item.invoiceCount)} hóa đơn</title>
        <rect x={left + band * index} y={top} width={band} height={plotHeight} className="report-chart-hit" />
        <rect x={center - barWidth / 2} y={Math.min(y(0),y(item.invoiceRevenue))} width={barWidth} height={barHeight} rx={4} className="report-revenue-bar" />
        {(index % labelStep === 0 || index === data.length - 1) && <text x={center} y={height - 18} textAnchor="middle" className="report-axis-label">{item.label}</text>}
      </g>
    })}
    <path d={line} className="report-collected-line" />
    {data.length <= 60 && data.map((item, index) => <circle key={item.from} cx={left + band * (index + .5)} cy={y(item.collectedAmount)} r={3.4} className="report-collected-point"><title>{item.label}: {currency.format(item.collectedAmount)}</title></circle>)}
  </svg></div>
}

function PaymentCompositionChart({ data }: { data: RevenueReport['timeline'] }) {
  if (data.length === 0) return <ReportEmpty />
  const width = 680
  const height = 248
  const left = 60
  const right = 16
  const top = 16
  const bottom = 44
  const plotWidth = width - left - right
  const plotHeight = height - top - bottom
  const stacks = data.map(i => [i.cashAmount,i.bankAmount,i.scheduledAmount])
  const maximum=Math.max(1,...stacks.map(row=>row.reduce((sum,v)=>sum+Math.max(0,v),0)))
  const minimum=Math.min(0,...stacks.map(row=>row.reduce((sum,v)=>sum+Math.min(0,v),0)))
  const band = plotWidth / data.length
  const barWidth = Math.max(5, Math.min(28, band * .62))
  const labelStep = Math.max(1, Math.ceil(data.length / 8))
  const segmentHeight = (value: number) => value / (maximum-minimum) * plotHeight

  return <div className="report-svg-wrap report-source-chart-wrap"><svg className="report-source-chart" viewBox={`0 0 ${width} ${height}`} role="img" aria-label="Biểu đồ cơ cấu tiền mặt, chuyển khoản và khoản góp dự kiến theo thời gian">
    <defs><pattern id="report-scheduled-pattern" width="7" height="7" patternUnits="userSpaceOnUse" patternTransform="rotate(35)"><rect width="7" height="7" className="report-scheduled-pattern-base" /><line x1="0" y1="0" x2="0" y2="7" className="report-scheduled-pattern-line" /></pattern></defs>
    {[0, .5, 1].map((ratio) => { const y = top + plotHeight - plotHeight * ratio; return <g key={ratio}><line x1={left} y1={y} x2={width - right} y2={y} className="report-grid-line" /><text x={left - 10} y={y + 4} textAnchor="end" className="report-axis-label">{formatCompactMoney(minimum+(maximum-minimum)*ratio)}</text></g> })}
    {data.map((item, index) => {
      const center = left + band * (index + .5)
      let positive=top+segmentHeight(maximum),negative=positive
      const segments=[item.cashAmount,item.bankAmount,item.scheduledAmount].map((amount,k)=>{
        const height=segmentHeight(Math.abs(amount))
        if(amount>0)positive-=height
        const y=amount>0?positive:negative
        if(amount<0)negative+=height
        return <rect key={k} x={center-barWidth/2} y={y} width={barWidth} height={height}
          className={['report-cash-bar','report-bank-bar'][k]} fill={k===2?'url(#report-scheduled-pattern)':undefined}/>
      })
      return <g key={item.from}><title>{item.label} · Tiền mặt {currency.format(item.cashAmount)} · Chuyển khoản {currency.format(item.bankAmount)} · Dự kiến {currency.format(item.scheduledAmount)}</title>{segments}{(index % labelStep === 0 || index === data.length - 1) && <text x={center} y={height - 15} textAnchor="middle" className="report-axis-label">{item.label}</text>}</g>
    })}
  </svg></div>
}

function BankingRanking({ data, selectedId, onSelect }: { data: RevenueReport['banking']; selectedId: string; onSelect: (id?: string) => void }) {
  if (data.length === 0) return <div className="report-empty report-banking-empty"><WalletCards size={24} /><strong>Chưa có giao dịch banking</strong><span>Thử mở rộng khoảng thời gian hoặc bỏ bớt bộ lọc.</span></div>
  const maximum = Math.max(1, ...data.map((item) => item.actualAmount))
  return <div className="report-banking-list">{data.slice(0, 8).map((item, index) => <button type="button" key={item.paymentAccountId ?? `${item.bankName}-${item.accountNumber}`} className={selectedId && selectedId === item.paymentAccountId ? 'is-selected' : ''} onClick={() => onSelect(item.paymentAccountId)} disabled={!item.paymentAccountId}><span className="report-bank-rank">{String(index + 1).padStart(2, '0')}</span><span className="report-bank-copy"><span><strong>{item.bankName}</strong><small>{item.accountNumber ? maskAccount(item.accountNumber) : item.name}{item.accountHolder ? ` · ${item.accountHolder}` : ''}</small></span><span><b>{currency.format(item.actualAmount)}</b><small>{percent.format(item.share)}%</small></span><i><em style={{ width: `${Math.max(0,item.actualAmount) / maximum * 100}%` }} /></i>{item.scheduledAmount > 0 && <small className="report-bank-scheduled">Dự kiến: {currency.format(item.scheduledAmount)}</small>}</span></button>)}</div>
}

function ReportLoading() {
  return <div className="report-empty"><BarChart3 size={24} /><strong>Đang tổng hợp số liệu</strong><span>Dữ liệu hóa đơn và thanh toán đang được đối chiếu.</span></div>
}

function ReportEmpty() {
  return <div className="report-empty"><CalendarDays size={24} /><strong>Chưa có dữ liệu trong kỳ</strong><span>Hãy thay đổi khoảng thời gian hoặc điều kiện lọc.</span></div>
}

function getPresetRange(preset: Exclude<Preset, 'custom'>) {
  const today = new Date(new Intl.DateTimeFormat('sv-SE',{timeZone:'Asia/Ho_Chi_Minh'}).format(new Date())+'T12:00:00')
  const y=today.getFullYear(),m=today.getMonth()
  if(preset==='yesterday'){today.setDate(today.getDate()-1);return {from:toDateInput(today),to:toDateInput(today)}}
  if(preset==='last-month')return {from:toDateInput(new Date(y,m-1,1)),to:toDateInput(new Date(y,m,0))}
  if(preset==='quarter')return {from:toDateInput(new Date(y,Math.floor(m/3)*3,1)),to:toDateInput(today)}
  const to = toDateInput(today)
  if (preset === 'today') return { from: to, to }
  if (preset === 'seven-days') { const from = new Date(today); from.setDate(from.getDate() - 6); return { from: toDateInput(from), to } }
  if (preset === 'year') return { from: `${today.getFullYear()}-01-01`, to }
  return { from: `${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, '0')}-01`, to }
}

function toDateInput(value: Date) {
  return `${value.getFullYear()}-${String(value.getMonth() + 1).padStart(2, '0')}-${String(value.getDate()).padStart(2, '0')}`
}

function formatCompactMoney(value: number) {
  const absolute = Math.abs(value)
  if (absolute >= 1_000_000_000) return `${percent.format(value / 1_000_000_000)} tỷ`
  if (absolute >= 1_000_000) return `${percent.format(value / 1_000_000)} tr`
  if (absolute >= 1_000) return `${percent.format(value / 1_000)} nghìn`
  return number.format(value)
}

function reportRangeTitle(from: string, to: string, groupBy: GroupBy) {
  const group = groupBy === 'day' ? 'Theo ngày' : groupBy === 'month' ? 'Theo tháng' : 'Theo năm'
  return `${group} · ${formatDate(from)} – ${formatDate(to)}`
}

function formatDate(value: string) {
  const [year, month, day] = value.split('-')
  return year && month && day ? `${day}/${month}/${year}` : value
}


function maskAccount(value: string) {
  const compact = value.replace(/\s+/g, '')
  return compact.length <= 4 ? compact : `•••• ${compact.slice(-4)}`
}

function paymentAccountOptionLabel(account: RevenueReportFilterOptions['paymentAccounts'][number]) {
  return [account.bankName, account.accountNumber ? maskAccount(account.accountNumber) : account.name, account.accountHolder].filter(Boolean).join(' · ')
}
