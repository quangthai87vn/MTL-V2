import './customerProfile.css'
import { useEffect, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { api } from '../lib/api'
import {
  customerLabels,
  changesFor,
  syncPayload,
  type Choices,
  type Identity,
  type Key,
} from '../lib/customerProfile'
import type { TradeInDetails } from '../types'
import { refreshProfiles } from '../lib/customerCache'

type Profile = Identity & { version: string; stored?: string; code: string }
type Props = {
  id?: string
  row?: TradeInDetails
  allowed: boolean
  seller: Identity
  confirmed: boolean
  manual: Choices
  syncOnly?: boolean
  busy?: boolean
}
export function useCustomerDiff({ id, row, allowed, seller, confirmed, manual, syncOnly, busy }: Props) {
  const client = useQueryClient()
  const [attempt, reload] = useState(0)
  const [snapshot, load] = useState<{ key: string; data?: Profile; error?: string }>()
  const [selection, select] = useState<{ key: string; values: Choices }>()
  const [saving, save] = useState(false)
  const [notice, say] = useState('')
  const original = id && row?.customer.id === id ? row : undefined
  const query = original ? '?receiptId=' + original.id + '&revision=' + original.revision : ''
  const key = (id ?? 'new') + query + ':' + attempt
  const current = snapshot?.key === key ? snapshot : undefined
  const profile = current?.data
  const choices = selection?.key === key ? selection.values : {}
  const loading = !!(id && allowed && !profile)
  useEffect(() => {
    if (!allowed || !id) return
    const ac = new AbortController()
    void api
      .get<Profile>('/api/trade-ins/customers/' + id + '/comparison' + query, ac.signal)
      .then((data) => {
        if (!ac.signal.aborted) load({ key, data })
      })
      .catch((e) => {
        if (!ac.signal.aborted) load({ key, error: e.message })
      })
    return () => ac.abort()
  }, [id, allowed, key, query])
  const stored = !!profile?.stored && (!seller.citizenId || seller.citizenId === profile.stored || !!syncOnly)
  const value = { ...seller, citizenId: stored ? profile?.stored : seller.citizenId }
  const rows =
    allowed && !loading
      ? changesFor(value, profile ?? {}, manual, choices, confirmed || stored).filter(
          (r) => id || r.key === 'address' || r.key === 'citizenId',
        )
      : []
  const payload = syncPayload(rows, profile?.version, stored)
  const count = payload.customerUpdate.fields.length
  const remaining = rows.filter((r) => !r.checked).map((r) => customerLabels[r.key])
  const result =
    (id ? (count ? 'Đã cập nhật ' + count + ' trường hồ sơ.' : 'Hồ sơ giữ nguyên.') : 'Đã tạo khách.') +
    (remaining.length ? ' Còn khác ở ' + remaining.join(', ') + '.' : '')
  const label = count ? 'Lưu phiếu & hồ sơ' : id ? 'Chỉ lưu phiếu' : 'Lưu phiếu & tạo khách'
  function refresh() {
    reload((x) => x + 1)
    select(undefined)
  }
  function all(check: boolean) {
    select({ key, values: Object.fromEntries(rows.map((r) => [r.key, check && !r.blocked])) })
  }
  async function reconcile() {
    if (
      !original ||
      saving ||
      !count ||
      !window.confirm('Cập nhật ' + count + ' trường từ phiếu đã lưu? Phiếu thu và tiền chi giữ nguyên.')
    )
      return
    save(true)
    try {
      await api.post('/api/trade-ins/' + original.id + '/customer-update', {
        customerId: id,
        revision: original.revision,
        customerUpdate: payload.customerUpdate,
      })
      refreshProfiles(client)
      refresh()
      say('Đã cập nhật hồ sơ. Phiếu thu giữ nguyên.')
    } catch (e) {
      say(e instanceof Error ? e.message : 'Chưa lưu được. Thử lại.')
    } finally {
      save(false)
    }
  }
  const display = (k: Key, v: string) => (!v ? 'Chưa có' : k === 'citizenId' ? '•••• ' + v.slice(-4) : v)
  const panel = (
    <section className="kh-diff">
      <strong>
        Đối chiếu hồ sơ {profile?.code} {rows.length ? '· Chọn ' + count + '/' + rows.length + ' trường' : ''}
      </strong>
      {!allowed ? (
        <p>Cần quyền quản lý Thu hàng và Khách hàng để sửa hồ sơ.</p>
      ) : (
        <>
          {loading ? (
            <p role="status">{current?.error || 'Đang tải hồ sơ…'}</p>
          ) : (
            <>
              {!!rows.length && (
                <>
                  <div className="kh-grid">
                    <span>Thông tin</span>
                    <span>Hồ sơ hiện tại</span>
                    <span>Trên phiếu thu</span>
                  </div>
                  {rows.map((r) => (
                    <label key={r.key} className="kh-grid">
                      <span>
                        <input
                          type="checkbox"
                          checked={r.checked}
                          disabled={saving || busy || r.blocked}
                          onChange={(e) => select({ key, values: { ...choices, [r.key]: e.target.checked } })}
                        />{' '}
                        {customerLabels[r.key]}
                      </span>
                      <span>{display(r.key, r.before)}</span>
                      <b>{display(r.key, r.after)}</b>
                      {r.blocked && (
                        <small>
                          {r.conflict
                            ? 'CCCD khác hồ sơ. Cần xác minh người bán.'
                            : 'Cần xác nhận đủ 12 số CCCD.'}
                        </small>
                      )}
                    </label>
                  ))}
                  <button type="button" disabled={busy || saving} onClick={() => all(true)}>
                    Chọn tất cả
                  </button>
                  <button type="button" disabled={busy || saving} onClick={() => all(false)}>
                    Bỏ chọn
                  </button>
                </>
              )}
              <p>
                {count
                  ? 'Sẽ cập nhật ' + payload.customerUpdate.fields.map((k) => customerLabels[k]).join(', ')
                  : id
                    ? 'Hồ sơ chung sẽ giữ nguyên.'
                    : 'Tạo khách với họ tên và số điện thoại.'}
              </p>
              {syncOnly && original && (
                <button type="button" disabled={!count || saving || busy} onClick={reconcile}>
                  Cập nhật hồ sơ từ phiếu
                </button>
              )}
            </>
          )}
          {id && (
            <button
              type="button"
              disabled={busy || saving}
              onClick={() => {
                refresh()
                say('')
              }}
            >
              Đối chiếu lại
            </button>
          )}
          {notice && <p role="status">{notice}</p>}
        </>
      )}
    </section>
  )
  return { panel, result, payload, label, count, loading, refresh, done: () => refreshProfiles(client) }
}
