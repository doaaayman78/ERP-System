import { useCallback, useEffect, useMemo, useState } from 'react';
import type { FormEvent } from 'react';
import { ArrowLeft, CreditCard, FileText, RefreshCw, Search, Truck } from 'lucide-react';
import {
  createSupplier,
  getSupplier,
  getSupplierTransactions,
  getSuppliers,
  setSupplierCreditLimit,
  setSupplierPaymentTerms,
  updateSupplier,
  type CreateSupplierPayload,
  type SupplierDetail,
  type SupplierListItem,
  type SupplierTransaction,
  type UpdateSupplierPayload,
} from '../../services/api';
import './procurement.css';

type DetailTab = 'overview' | 'transactions';

interface Props { language: string }

const dateLabel = (value: string | null | undefined, locale: string) => value
  ? new Date(value).toLocaleDateString(locale === 'ar' ? 'ar-EG' : 'en-GB')
  : '—';

const money = (value: number) => value.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

const emptyCreateForm = {
  entityType: 'ORGANIZATION' as 'ORGANIZATION' | 'PERSON',
  legalName: '',
  displayName: '',
  phone: '',
  email: '',
  address: '',
  taxNumber: '',
  commercialRegistrationNumber: '',
  notes: '',
  creditLimit: '0',
  paymentTermsDays: '0',
  alsoCustomer: false,
};

export function SuppliersPage({ language }: Props) {
  const ar = language === 'ar';
  const [items, setItems] = useState<SupplierListItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [includeInactive, setIncludeInactive] = useState(true);

  const [selected, setSelected] = useState<SupplierDetail | null>(null);
  const [tab, setTab] = useState<DetailTab>('overview');
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState('');
  const [transactions, setTransactions] = useState<SupplierTransaction[]>([]);

  const [showCreate, setShowCreate] = useState(false);
  const [createForm, setCreateForm] = useState(emptyCreateForm);
  const [createBusy, setCreateBusy] = useState(false);
  const [createMessage, setCreateMessage] = useState('');

  const [editForm, setEditForm] = useState<UpdateSupplierPayload | null>(null);
  const [editBusy, setEditBusy] = useState(false);
  const [editMessage, setEditMessage] = useState('');

  const [creditLimitInput, setCreditLimitInput] = useState('0');
  const [paymentTermsInput, setPaymentTermsInput] = useState('0');
  const [termsBusy, setTermsBusy] = useState(false);
  const [termsMessage, setTermsMessage] = useState('');

  const loadSuppliers = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      setItems(await getSuppliers({ search, status: statusFilter || undefined, includeInactive }));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to load suppliers.');
    } finally {
      setLoading(false);
    }
  }, [search, statusFilter, includeInactive]);

  useEffect(() => { void loadSuppliers(); }, [loadSuppliers]);

  const activeCount = items.filter(item => item.status === 'ACTIVE').length;
  const blockedCount = items.filter(item => item.status === 'BLOCKED').length;
  const totalBalance = useMemo(() => items.reduce((sum, item) => sum + item.balance, 0), [items]);

  const openSupplier = async (supplierId: number) => {
    setDetailLoading(true);
    setDetailError('');
    setTab('overview');
    setEditMessage('');
    setTermsMessage('');
    try {
      const detail = await getSupplier(supplierId);
      setSelected(detail);
      setEditForm({
        legalName: detail.legalName,
        displayName: detail.displayName,
        phone: detail.phone,
        email: detail.email,
        address: detail.address,
        taxNumber: detail.taxNumber,
        commercialRegistrationNumber: detail.commercialRegistrationNumber,
        notes: detail.notes,
        status: (detail.status as 'ACTIVE' | 'INACTIVE' | 'BLOCKED') ?? 'ACTIVE',
      });
      setCreditLimitInput(String(detail.creditLimit));
      setPaymentTermsInput(String(detail.paymentTermsDays));
    } catch (err) {
      setDetailError(err instanceof Error ? err.message : 'Unable to load supplier details.');
    } finally {
      setDetailLoading(false);
    }
  };

  const loadTransactions = useCallback(async () => {
    if (!selected) return;
    setDetailLoading(true);
    setDetailError('');
    try {
      setTransactions(await getSupplierTransactions(selected.supplierId));
    } catch (err) {
      setDetailError(err instanceof Error ? err.message : 'Unable to load supplier transactions.');
    } finally {
      setDetailLoading(false);
    }
  }, [selected]);

  useEffect(() => { if (tab === 'transactions') void loadTransactions(); }, [tab, loadTransactions]);

  const backToList = () => { setSelected(null); setTransactions([]); };

  const submitCreate = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setCreateBusy(true);
    setCreateMessage('');
    try {
      const payload: CreateSupplierPayload = {
        entityType: createForm.entityType,
        legalName: createForm.legalName.trim(),
        displayName: createForm.displayName.trim() || null,
        phone: createForm.phone.trim() || null,
        email: createForm.email.trim() || null,
        address: createForm.address.trim() || null,
        taxNumber: createForm.taxNumber.trim() || null,
        commercialRegistrationNumber: createForm.commercialRegistrationNumber.trim() || null,
        notes: createForm.notes.trim() || null,
        creditLimit: Number(createForm.creditLimit) || 0,
        paymentTermsDays: Number(createForm.paymentTermsDays) || 0,
        alsoCustomer: createForm.alsoCustomer,
      };
      await createSupplier(payload);
      setCreateForm(emptyCreateForm);
      setShowCreate(false);
      await loadSuppliers();
    } catch (err) {
      setCreateMessage(err instanceof Error ? err.message : 'Unable to create supplier.');
    } finally {
      setCreateBusy(false);
    }
  };

  const submitEdit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selected || !editForm) return;
    setEditBusy(true);
    setEditMessage('');
    try {
      await updateSupplier(selected.supplierId, {
        ...editForm,
        legalName: editForm.legalName.trim(),
        displayName: editForm.displayName?.trim() || null,
        phone: editForm.phone?.trim() || null,
        email: editForm.email?.trim() || null,
        address: editForm.address?.trim() || null,
        taxNumber: editForm.taxNumber?.trim() || null,
        commercialRegistrationNumber: editForm.commercialRegistrationNumber?.trim() || null,
        notes: editForm.notes?.trim() || null,
      });
      setEditMessage(ar ? 'تم حفظ بيانات المورد.' : 'Supplier details saved.');
      await openSupplier(selected.supplierId);
      await loadSuppliers();
    } catch (err) {
      setEditMessage(err instanceof Error ? err.message : 'Unable to save supplier.');
    } finally {
      setEditBusy(false);
    }
  };

  const submitTerms = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selected) return;
    setTermsBusy(true);
    setTermsMessage('');
    try {
      await setSupplierCreditLimit(selected.supplierId, Number(creditLimitInput) || 0);
      await setSupplierPaymentTerms(selected.supplierId, Number(paymentTermsInput) || 0);
      setTermsMessage(ar ? 'تم تحديث حد الائتمان وفترة السداد.' : 'Credit limit and payment terms updated.');
      await openSupplier(selected.supplierId);
      await loadSuppliers();
    } catch (err) {
      setTermsMessage(err instanceof Error ? err.message : 'Unable to update credit terms.');
    } finally {
      setTermsBusy(false);
    }
  };

  if (!selected) {
    return (
      <section className="supplier-module" dir={ar ? 'rtl' : 'ltr'}>
        <div className="supplier-module-header">
          <div>
            <span className="supplier-eyebrow">{ar ? 'المشتريات' : 'PROCUREMENT'}</span>
            <h1>{ar ? 'الموردون' : 'Suppliers'}</h1>
            <p>{ar ? 'إدارة ملفات الموردين وحدود الائتمان وأرصدة المستحقات.' : 'Manage supplier profiles, credit terms and outstanding balances.'}</p>
          </div>
          <div className="supplier-header-actions">
            <button type="button" className="supplier-primary" onClick={() => setShowCreate(value => !value)}>
              <Truck size={15}/>{ar ? '+ مورد جديد' : '+ New supplier'}
            </button>
            <button className="supplier-refresh" onClick={() => void loadSuppliers()} disabled={loading}>
              <RefreshCw size={15}/>{ar ? 'تحديث' : 'Refresh'}
            </button>
          </div>
        </div>

        <div className="supplier-metrics">
          <article><span>{ar ? 'إجمالي الموردين' : 'Total Suppliers'}</span><strong>{loading ? '—' : items.length}</strong></article>
          <article><span>{ar ? 'الموردون النشطون' : 'Active Suppliers'}</span><strong>{loading ? '—' : activeCount}</strong></article>
          <article><span>{ar ? 'محظورون' : 'Blocked'}</span><strong>{loading ? '—' : blockedCount}</strong></article>
          <article><span>{ar ? 'إجمالي الرصيد المستحق' : 'Total Outstanding Balance'}</span><strong>{loading ? '—' : money(totalBalance)}</strong></article>
        </div>

        {showCreate && (
          <div className="supplier-directory" style={{ marginBottom: 18 }}>
            <div className="supplier-directory-header">
              <div><h2>{ar ? 'إضافة مورد' : 'Add supplier'}</h2><p>{ar ? 'أدخلي بيانات المورد الأساسية وحدود الائتمان.' : 'Enter the supplier core details and credit terms.'}</p></div>
            </div>
            {createMessage && <div className="supplier-message" role="status">{createMessage}</div>}
            <form className="supplier-form-grid" onSubmit={submitCreate}>
              <label>{ar ? 'نوع الكيان' : 'Entity type'}
                <select value={createForm.entityType} onChange={e => setCreateForm({ ...createForm, entityType: e.target.value as 'ORGANIZATION' | 'PERSON' })}>
                  <option value="ORGANIZATION">{ar ? 'شركة' : 'Organization'}</option>
                  <option value="PERSON">{ar ? 'فرد' : 'Person'}</option>
                </select>
              </label>
              <label>{ar ? 'الاسم القانوني' : 'Legal name'}
                <input required maxLength={250} value={createForm.legalName} onChange={e => setCreateForm({ ...createForm, legalName: e.target.value })}/>
              </label>
              <label>{ar ? 'اسم العرض (اختياري)' : 'Display name (optional)'}
                <input value={createForm.displayName} onChange={e => setCreateForm({ ...createForm, displayName: e.target.value })}/>
              </label>
              <label>{ar ? 'الهاتف' : 'Phone'}
                <input value={createForm.phone} onChange={e => setCreateForm({ ...createForm, phone: e.target.value })}/>
              </label>
              <label>{ar ? 'البريد الإلكتروني' : 'Email'}
                <input type="email" value={createForm.email} onChange={e => setCreateForm({ ...createForm, email: e.target.value })}/>
              </label>
              <label>{ar ? 'العنوان' : 'Address'}
                <input value={createForm.address} onChange={e => setCreateForm({ ...createForm, address: e.target.value })}/>
              </label>
              <label>{ar ? 'الرقم الضريبي' : 'Tax number'}
                <input value={createForm.taxNumber} onChange={e => setCreateForm({ ...createForm, taxNumber: e.target.value })}/>
              </label>
              <label>{ar ? 'السجل التجاري' : 'Commercial registration'}
                <input value={createForm.commercialRegistrationNumber} onChange={e => setCreateForm({ ...createForm, commercialRegistrationNumber: e.target.value })}/>
              </label>
              <label>{ar ? 'حد الائتمان' : 'Credit limit'}
                <input type="number" min="0" step="0.01" value={createForm.creditLimit} onChange={e => setCreateForm({ ...createForm, creditLimit: e.target.value })}/>
              </label>
              <label>{ar ? 'فترة السداد (أيام)' : 'Payment terms (days)'}
                <input type="number" min="0" step="1" value={createForm.paymentTermsDays} onChange={e => setCreateForm({ ...createForm, paymentTermsDays: e.target.value })}/>
              </label>
              <label>{ar ? 'ملاحظات' : 'Notes'}
                <input value={createForm.notes} onChange={e => setCreateForm({ ...createForm, notes: e.target.value })}/>
              </label>
              <label style={{ flexDirection: 'row', alignItems: 'center', gap: 8 }}>
                <input type="checkbox" checked={createForm.alsoCustomer} onChange={e => setCreateForm({ ...createForm, alsoCustomer: e.target.checked })}/>
                {ar ? 'هذا الكيان عميل أيضًا' : 'This entity is also a customer'}
              </label>
              <div className="supplier-form-actions">
                <button className="supplier-primary" disabled={createBusy}>{createBusy ? (ar ? 'جارٍ الحفظ...' : 'Saving...') : (ar ? 'حفظ المورد' : 'Save supplier')}</button>
                <button type="button" className="supplier-secondary" onClick={() => setShowCreate(false)}>{ar ? 'إلغاء' : 'Cancel'}</button>
              </div>
            </form>
          </div>
        )}

        <div className="supplier-directory">
          <div className="supplier-directory-header">
            <div><h2>{ar ? 'دليل الموردين' : 'Supplier Directory'}</h2><p>{ar ? 'اضغطي على مورد لعرض التفاصيل والمعاملات.' : 'Select a supplier to view details and transactions.'}</p></div>
            <div style={{ display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap' }}>
              <label className="supplier-search"><Search size={15}/><input value={search} onChange={event => setSearch(event.target.value)} placeholder={ar ? 'ابحث بالاسم أو الكود أو الهاتف...' : 'Search by name, code or phone...'}/></label>
              <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)} style={{ height: 36, borderRadius: 7, border: '1px solid #dce7ea', padding: '0 10px' }}>
                <option value="">{ar ? 'كل الحالات' : 'All statuses'}</option>
                <option value="ACTIVE">{ar ? 'نشط' : 'Active'}</option>
                <option value="INACTIVE">{ar ? 'غير نشط' : 'Inactive'}</option>
                <option value="BLOCKED">{ar ? 'محظور' : 'Blocked'}</option>
              </select>
              <label style={{ display: 'flex', alignItems: 'center', gap: 6, fontSize: 11, color: '#617985' }}>
                <input type="checkbox" checked={includeInactive} onChange={e => setIncludeInactive(e.target.checked)}/>
                {ar ? 'عرض غير النشط' : 'Include inactive'}
              </label>
            </div>
          </div>
          {error && <div className="supplier-error" role="alert"><span>{error}</span><button onClick={() => void loadSuppliers()}>{ar ? 'إعادة المحاولة' : 'Retry'}</button></div>}
          {loading && items.length === 0 ? (
            <div className="supplier-empty">{ar ? 'جاري تحميل البيانات...' : 'Loading supplier data...'}</div>
          ) : !error && items.length === 0 ? (
            <div className="supplier-empty"><Truck size={28}/><p>{ar ? 'لا يوجد موردون مطابقون.' : 'No matching suppliers found.'}</p></div>
          ) : !error ? (
            <div className="supplier-table-wrapper">
              <table className="supplier-table">
                <thead>
                  <tr>
                    <th>{ar ? 'الكود' : 'Code'}</th>
                    <th>{ar ? 'اسم المورد' : 'Supplier'}</th>
                    <th>{ar ? 'الهاتف' : 'Phone'}</th>
                    <th>{ar ? 'حد الائتمان' : 'Credit limit'}</th>
                    <th>{ar ? 'فترة السداد' : 'Terms'}</th>
                    <th>{ar ? 'الرصيد' : 'Balance'}</th>
                    <th>{ar ? 'الحالة' : 'Status'}</th>
                    <th>{ar ? 'التفاصيل' : 'Open'}</th>
                  </tr>
                </thead>
                <tbody>
                  {items.map(item => (
                    <tr key={item.supplierId}>
                      <td><span className="supplier-code">{item.entityCode}</span></td>
                      <td><strong>{item.displayName || item.name}</strong></td>
                      <td>{item.phone || '—'}</td>
                      <td>{money(item.creditLimit)}</td>
                      <td>{item.paymentTermsDays} {ar ? 'يوم' : 'days'}</td>
                      <td>{money(item.balance)}</td>
                      <td><span className={`supplier-status ${item.status === 'ACTIVE' ? 'active' : 'inactive'}`}>{item.status}</span></td>
                      <td><button className="supplier-open" onClick={() => void openSupplier(item.supplierId)}>{ar ? 'فتح' : 'Open'} <span>›</span></button></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : null}
          <div className="supplier-footer">{ar ? `عدد النتائج: ${items.length}` : `Showing ${items.length} suppliers`}</div>
        </div>
      </section>
    );
  }

  const tabs: { id: DetailTab; label: string; icon: typeof FileText }[] = [
    { id: 'overview', label: ar ? 'نظرة عامة' : 'Overview', icon: CreditCard },
    { id: 'transactions', label: ar ? 'المعاملات' : 'Transactions', icon: FileText },
  ];

  return (
    <section className="supplier-module" dir={ar ? 'rtl' : 'ltr'}>
      <div className="supplier-module-header">
        <div>
          <button className="supplier-back" onClick={backToList}><ArrowLeft size={15}/>{ar ? 'كل الموردين' : 'All suppliers'}</button>
          <span className="supplier-eyebrow">{selected.entityCode}</span>
          <h1>{selected.displayName || selected.legalName}</h1>
          <p>{selected.address || (ar ? 'ملف المورد وتفاصيل الحساب' : 'Supplier profile and account details')}</p>
        </div>
        <div className="supplier-header-actions">
          <button className="supplier-refresh" onClick={() => void openSupplier(selected.supplierId)} disabled={detailLoading}><RefreshCw size={15}/>{ar ? 'تحديث البيانات' : 'Refresh data'}</button>
        </div>
      </div>

      <div className="supplier-detail-tabs">
        {tabs.map(item => {
          const Icon = item.icon;
          return <button key={item.id} className={tab === item.id ? 'selected' : ''} onClick={() => setTab(item.id)}><Icon size={16}/>{item.label}</button>;
        })}
      </div>

      {detailError && <div className="supplier-error" role="alert"><span>{detailError}</span><button onClick={() => void openSupplier(selected.supplierId)}>{ar ? 'إعادة المحاولة' : 'Retry'}</button></div>}

      {tab === 'overview' && editForm && (
        <div className="supplier-directory">
          <div className="supplier-directory-header">
            <div><h2>{ar ? 'بيانات المورد' : 'Supplier details'}</h2><p>{ar ? 'تعديل بيانات الاتصال والحالة مع الحفاظ على المعاملات المرتبطة.' : 'Edit contact details and status; linked transactions are preserved.'}</p></div>
            <div style={{ display: 'flex', gap: 18 }}>
              <div><span style={{ fontSize: 10, color: '#788e98', display: 'block' }}>{ar ? 'الرصيد المستحق' : 'Outstanding balance'}</span><strong style={{ fontSize: 18, color: '#173b4d' }}>{money(selected.balance)}</strong></div>
            </div>
          </div>
          {editMessage && <div className="supplier-message" role="status">{editMessage}</div>}
          <form className="supplier-form-grid" onSubmit={submitEdit}>
            <label>{ar ? 'الاسم القانوني' : 'Legal name'}<input required maxLength={250} value={editForm.legalName} onChange={e => setEditForm({ ...editForm, legalName: e.target.value })}/></label>
            <label>{ar ? 'اسم العرض' : 'Display name'}<input value={editForm.displayName ?? ''} onChange={e => setEditForm({ ...editForm, displayName: e.target.value })}/></label>
            <label>{ar ? 'الهاتف' : 'Phone'}<input value={editForm.phone ?? ''} onChange={e => setEditForm({ ...editForm, phone: e.target.value })}/></label>
            <label>{ar ? 'البريد الإلكتروني' : 'Email'}<input type="email" value={editForm.email ?? ''} onChange={e => setEditForm({ ...editForm, email: e.target.value })}/></label>
            <label>{ar ? 'العنوان' : 'Address'}<input value={editForm.address ?? ''} onChange={e => setEditForm({ ...editForm, address: e.target.value })}/></label>
            <label>{ar ? 'الرقم الضريبي' : 'Tax number'}<input value={editForm.taxNumber ?? ''} onChange={e => setEditForm({ ...editForm, taxNumber: e.target.value })}/></label>
            <label>{ar ? 'السجل التجاري' : 'Commercial registration'}<input value={editForm.commercialRegistrationNumber ?? ''} onChange={e => setEditForm({ ...editForm, commercialRegistrationNumber: e.target.value })}/></label>
            <label>{ar ? 'الحالة' : 'Status'}
              <select value={editForm.status} onChange={e => setEditForm({ ...editForm, status: e.target.value as 'ACTIVE' | 'INACTIVE' | 'BLOCKED' })}>
                <option value="ACTIVE">{ar ? 'نشط' : 'Active'}</option>
                <option value="INACTIVE">{ar ? 'غير نشط' : 'Inactive'}</option>
                <option value="BLOCKED">{ar ? 'محظور' : 'Blocked'}</option>
              </select>
            </label>
            <label>{ar ? 'ملاحظات' : 'Notes'}<input value={editForm.notes ?? ''} onChange={e => setEditForm({ ...editForm, notes: e.target.value })}/></label>
            <div className="supplier-form-actions"><button className="supplier-primary" disabled={editBusy}>{editBusy ? (ar ? 'جارٍ الحفظ...' : 'Saving...') : (ar ? 'حفظ التعديلات' : 'Save changes')}</button></div>
          </form>

          <div className="supplier-directory-header" style={{ borderTop: '1px solid #edf1f2' }}>
            <div><h2>{ar ? 'حد الائتمان وفترة السداد' : 'Credit limit & payment terms'}</h2><p>{ar ? 'يحدد الحد المسموح به من المديونية وعدد أيام السداد المتفق عليها.' : 'Controls the permitted outstanding amount and agreed payment period.'}</p></div>
          </div>
          {termsMessage && <div className="supplier-message" role="status">{termsMessage}</div>}
          <form className="supplier-form-grid" onSubmit={submitTerms}>
            <label>{ar ? 'حد الائتمان' : 'Credit limit'}<input type="number" min="0" step="0.01" value={creditLimitInput} onChange={e => setCreditLimitInput(e.target.value)}/></label>
            <label>{ar ? 'فترة السداد (أيام)' : 'Payment terms (days)'}<input type="number" min="0" step="1" value={paymentTermsInput} onChange={e => setPaymentTermsInput(e.target.value)}/></label>
            <div className="supplier-form-actions"><button className="supplier-primary" disabled={termsBusy}>{termsBusy ? (ar ? 'جارٍ الحفظ...' : 'Saving...') : (ar ? 'تحديث' : 'Update')}</button></div>
          </form>
        </div>
      )}

      {tab === 'transactions' && (
        <div className="supplier-directory">
          <div className="supplier-directory-header">
            <div><h2>{ar ? 'معاملات المورد' : 'Supplier Transactions'}</h2><p>{ar ? 'سجل المدفوعات المرحّلة لهذا المورد.' : 'Posted payment history recorded for this supplier.'}</p></div>
            <strong>{transactions.length} {ar ? 'عملية' : 'entries'}</strong>
          </div>
          {detailLoading ? (
            <div className="supplier-empty">{ar ? 'جاري تحميل البيانات...' : 'Loading...'}</div>
          ) : transactions.length ? (
            <div className="supplier-table-wrapper">
              <table className="supplier-table">
                <thead><tr><th>{ar ? 'التاريخ' : 'Date'}</th><th>{ar ? 'المرجع' : 'Reference'}</th><th>{ar ? 'النوع' : 'Type'}</th><th>{ar ? 'المبلغ' : 'Amount'}</th></tr></thead>
                <tbody>
                  {transactions.map((entry, index) => (
                    <tr key={`${entry.reference}-${index}`}>
                      <td>{dateLabel(entry.statementDate, language)}</td>
                      <td><span className="supplier-code">{entry.reference || '—'}</span></td>
                      <td>{entry.entryType}</td>
                      <td>{money(entry.amount)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : (
            <div className="supplier-empty">{ar ? 'لا توجد معاملات مسجلة لهذا المورد بعد.' : 'No transactions recorded for this supplier yet.'}</div>
          )}
        </div>
      )}
    </section>
  );
}
