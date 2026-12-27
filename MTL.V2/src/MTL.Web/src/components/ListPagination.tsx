import { ChevronLeft, ChevronRight } from 'lucide-react'

export function ListPagination({
  page,
  pageSize,
  total,
  setPageSize,
  setPage,
  visible,
  label,
}: {
  page: number
  pageSize: number
  total: number
  setPageSize: (n: number) => void
  setPage: (n: number) => void
  visible: boolean
  label: string
}) {
  const pageCount = Math.max(1, Math.ceil(total / pageSize))
  const firstItem = total === 0 ? 0 : (page - 1) * pageSize + 1
  const lastItem = Math.min(page * pageSize, total)
  return (
    <div className="pagination-bar" style={{ visibility: visible ? undefined : 'hidden' }}>
      <div className="pagination-summary">
        <span>
          Hiển thị{' '}
          <strong>
            {firstItem}–{lastItem}
          </strong>{' '}
          trên <strong>{total.toLocaleString('vi-VN')}</strong>
        </span>
        <label>
          <span>Mỗi trang</span>
          <select
            value={pageSize}
            onChange={(event) => {
              setPageSize(Number(event.target.value))
              setPage(1)
            }}
          >
            <option value={25}>25</option>
            <option value={50}>50</option>
            <option value={100}>100</option>
          </select>
        </label>
      </div>
      <nav className="pagination" aria-label={label}>
        <button onClick={() => setPage(Math.max(1, page - 1))} disabled={page <= 1} aria-label="Trang trước">
          <ChevronLeft size={18} />
        </button>
        {paginationItems(page, pageCount).map((item, index) =>
          item === '…' ? (
            <span key={`ellipsis-${index}`}>…</span>
          ) : (
            <button
              key={item}
              className={item === page ? 'is-active' : ''}
              onClick={() => setPage(item)}
              aria-current={item === page ? 'page' : undefined}
            >
              {item}
            </button>
          ),
        )}
        <button
          onClick={() => setPage(Math.min(pageCount, page + 1))}
          disabled={page >= pageCount}
          aria-label="Trang sau"
        >
          <ChevronRight size={18} />
        </button>
      </nav>
    </div>
  )
}

function paginationItems(current: number, total: number): Array<number | '…'> {
  if (total <= 7) return Array.from({ length: total }, (_, index) => index + 1)
  if (current <= 4) return [1, 2, 3, 4, 5, '…', total]
  if (current >= total - 3) return [1, '…', total - 4, total - 3, total - 2, total - 1, total]
  return [1, '…', current - 1, current, current + 1, '…', total]
}
