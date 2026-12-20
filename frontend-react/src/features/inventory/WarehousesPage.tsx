import { useCallback, useEffect, useMemo, useState } from 'react';
import type { FormEvent } from 'react';
import { ArrowLeft, CalendarClock, ClipboardList, MapPin, Package, RefreshCw, Search, Warehouse as WarehouseIcon } from 'lucide-react';
import type { LucideIcon } from 'lucide-react';
import {
  addWarehouseReceiptLine,
  confirmWarehouseReceipt,
  createWarehouseReceipt,
  deleteWarehouseReceiptLine,
  getBatchStock,
  getProducts,
  getStockBalances,
  getWarehouseLocations,
  getWarehouseReceiptLines,
  getWarehouseReceipts,
  getWarehouses,
  updateWarehouseReceiptLine,
  type AddWarehouseReceiptLineRequest,
  type BatchStock,
  type CatalogProduct,
  type StockBalance,
  type StorageLocation,
  type Warehouse,
  type WarehouseReceipt,
  type WarehouseReceiptLine,
} from '../../services/api';
import { CatalogPage } from '../catalog/CatalogPage';
import './inventory.css';

type DetailTab = 'stock' | 'batches' | 'locations' | 'receipts';

interface Props { language: string; canManageProducts?: boolean }

const dateLabel = (value: string | null | undefined, locale: string) => value
  ? new Date(value).toLocaleDateString(locale === 'ar' ? 'ar-EG' : 'en-GB')
  : '—';

export function WarehousesPage({ language, canManageProducts = true }: Props) {
  const ar = language === 'ar';
  const [items, setItems] = useState<Warehouse[]>([]);
  const [inventoryArea, setInventoryArea] = useState<'warehouses' | 'products'>('warehouses');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [search, setSearch] = useState('');
  const [selectedWarehouse, setSelectedWarehouse] = useState<Warehouse | null>(null);
  const [tab, setTab] = useState<DetailTab>('stock');
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState('');
  const [stock, setStock] = useState<StockBalance[]>([]);
  const [batches, setBatches] = useState<BatchStock[]>([]);
  const [locations, setLocations] = useState<StorageLocation[]>([]);
  const [receipts, setReceipts] = useState<WarehouseReceipt[]>([]);
  const [selectedReceipt, setSelectedReceipt] = useState<WarehouseReceipt | null>(null);
  const [receiptLines, setReceiptLines] = useState<WarehouseReceiptLine[]>([]);
  const [actorUserId, setActorUserId] = useState('');
  const [supplierId, setSupplierId] = useState('');
  const [locationId, setLocationId] = useState('');
  const [showNewReceipt, setShowNewReceipt] = useState(false);
  const [products, setProducts] = useState<CatalogProduct[]>([]);
  const [lineProductId, setLineProductId] = useState('');
  const [lineUnitId, setLineUnitId] = useState('');
  const [editingLineId, setEditingLineId] = useState<number | null>(null);
  const [lineSupplierLot, setLineSupplierLot] = useState('');
  const [lineManufactureDate, setLineManufactureDate] = useState('');
  const [lineQuantity, setLineQuantity] = useState('1');
  const [lineBonus, setLineBonus] = useState('0');
  const [linePrice, setLinePrice] = useState('0');
  const [lineDiscount, setLineDiscount] = useState('0');
  const [lineExpiry, setLineExpiry] = useState('');
  const [receiptBusy, setReceiptBusy] = useState(false);
  const [receiptMessage, setReceiptMessage] = useState('');

  const loadWarehouses = useCallback(async () => {
    setLoading(true);
    setError('');
    try { setItems(await getWarehouses()); }
    catch (err) { setError(err instanceof Error ? err.message : 'Unable to load warehouses.'); }
    finally { setLoading(false); }
  }, []);

  useEffect(() => { void loadWarehouses(); }, [loadWarehouses]);

  const filteredItems = useMemo(() => {
    const value = search.trim().toLowerCase();
    if (!value) return items;
    return items.filter(item => [item.name, item.code, item.address ?? ''].some(field => field.toLowerCase().includes(value)));
  }, [items, search]);

  const loadDetail = useCallback(async () => {
    if (!selectedWarehouse) return;
    setDetailLoading(true);
    setDetailError('');
    try {
      if (tab === 'stock') setStock(await getStockBalances(selectedWarehouse.warehouseId));
      if (tab === 'batches') setBatches(await getBatchStock(selectedWarehouse.warehouseId));
      if (tab === 'locations') setLocations(await getWarehouseLocations(selectedWarehouse.warehouseId));
      if (tab === 'receipts') setReceipts(await getWarehouseReceipts(selectedWarehouse.warehouseId));
    } catch (err) {
      setDetailError(err instanceof Error ? err.message : 'Unable to load warehouse details.');
    } finally { setDetailLoading(false); }
  }, [selectedWarehouse, tab]);

  useEffect(() => { void loadDetail(); }, [loadDetail]);

  const openWarehouse = (warehouse: Warehouse) => {
    setSelectedWarehouse(warehouse);
    setSelectedReceipt(null);
    setReceiptLines([]);
    setTab('stock');
  };

  const openReceipt = async (receipt: WarehouseReceipt) => {
    setSelectedReceipt(receipt);
    setReceiptMessage('');
    try {
      const [lines, productData] = await Promise.all([
        getWarehouseReceiptLines(receipt.receiptId), getProducts({ limit: 200 }),
      ]);
      setReceiptLines(lines); setProducts(productData);
    }
    catch (err) { setReceiptMessage(err instanceof Error ? err.message : 'Unable to load receipt lines.'); }
  };

  const openNewReceipt = async () => {
    setReceiptMessage('');
    try {
      const [productData, locationData] = await Promise.all([
        getProducts({ limit: 200 }),
        selectedWarehouse ? getWarehouseLocations(selectedWarehouse.warehouseId) : Promise.resolve([]),
      ]);
      setProducts(productData); setLocations(locationData); setShowNewReceipt(true);
    }
    catch (err) { setReceiptMessage(err instanceof Error ? err.message : 'Unable to load products.'); }
  };

  const createReceipt = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selectedWarehouse) return;
    setReceiptBusy(true); setReceiptMessage('');
    try {
      const result = await createWarehouseReceipt({
        supplierId: Number(supplierId), warehouseId: selectedWarehouse.warehouseId,
        locationId: Number(locationId), receivedBy: Number(actorUserId),
      });
      setSelectedReceipt(result);
      setReceiptLines([]);
      setShowNewReceipt(false);
      setTab('receipts');
      setReceiptMessage(ar ? `تم إنشاء إذن الاستلام ${result.receiptNumber}. أضيفي الأصناف ثم أكدي الاستلام.` : `Receipt ${result.receiptNumber} created. Add lines, then confirm it.`);
      setReceipts(await getWarehouseReceipts(selectedWarehouse.warehouseId));
    } catch (err) { setReceiptMessage(err instanceof Error ? err.message : 'Unable to create receipt.'); }
    finally { setReceiptBusy(false); }
  };

  const addLine = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selectedReceipt) return;
    const product = products.find(item => item.productId === Number(lineProductId))
      ?? (await getProducts({ limit: 200 })).find(item => item.productId === Number(lineProductId));
    const unitId = lineUnitId ? Number(lineUnitId) : product?.baseUnitId;
    if (!product || !unitId) { setReceiptMessage(ar ? 'اختاري منتجًا ووحدة صحيحة.' : 'Select a valid product and unit.'); return; }
    setReceiptBusy(true); setReceiptMessage('');
    try {
      const payload: AddWarehouseReceiptLineRequest = {
        productId: product.productId, unitId,
        quantity: Number(lineQuantity), bonusQuantity: Number(lineBonus),
        purchasePrice: Number(linePrice), discount: Number(lineDiscount),
        expiryDate: lineExpiry || null, supplierLotNumber: lineSupplierLot || null,
        manufactureDate: lineManufactureDate || null,
      };
      if (editingLineId) await updateWarehouseReceiptLine(selectedReceipt.receiptId, editingLineId, payload);
      else await addWarehouseReceiptLine(selectedReceipt.receiptId, payload);
      setReceiptLines(await getWarehouseReceiptLines(selectedReceipt.receiptId));
      setLineProductId(''); setLineUnitId(''); setEditingLineId(null); setLineQuantity('1'); setLineBonus('0'); setLinePrice('0'); setLineDiscount('0'); setLineExpiry(''); setLineSupplierLot(''); setLineManufactureDate('');
    } catch (err) { setReceiptMessage(err instanceof Error ? err.message : 'Unable to add receipt line.'); }
    finally { setReceiptBusy(false); }
  };

  const editReceiptLine = (line: WarehouseReceiptLine) => {
    setEditingLineId(line.receiptLineId); setLineProductId(String(line.productId)); setLineUnitId(String(line.unitId));
    setLineQuantity(String(line.quantity)); setLineBonus(String(line.bonusQuantity)); setLinePrice(String(line.purchasePrice));
    setLineDiscount(String(line.discount)); setLineExpiry(line.expiryDate || '');
    setLineSupplierLot(line.supplierLotNumber || ''); setLineManufactureDate(line.manufactureDate || '');
  };

  const removeReceiptLine = async (lineId: number) => {
    if (!selectedReceipt || !window.confirm(ar ? 'حذف هذا الصنف من مسودة الاستلام؟' : 'Delete this line from the draft receipt?')) return;
    setReceiptBusy(true); setReceiptMessage('');
    try { await deleteWarehouseReceiptLine(selectedReceipt.receiptId, lineId); setReceiptLines(await getWarehouseReceiptLines(selectedReceipt.receiptId)); }
    catch (err) { setReceiptMessage(err instanceof Error ? err.message : 'Unable to delete receipt line.'); }
    finally { setReceiptBusy(false); }
  };

  const confirmReceipt = async () => {
    if (!selectedReceipt) return;
    if (!actorUserId || Number(actorUserId) <= 0) { setReceiptMessage(ar ? 'أدخلي رقم المستخدم الذي يؤكد الاستلام.' : 'Enter the confirming user ID.'); return; }
    setReceiptBusy(true); setReceiptMessage('');
    try {
      await confirmWarehouseReceipt(selectedReceipt.receiptId, Number(actorUserId));
      const updated = await getWarehouseReceipts(selectedReceipt.warehouseId);
      setReceipts(updated);
      const latest = updated.find(item => item.receiptId === selectedReceipt.receiptId);
      if (latest) setSelectedReceipt(latest);
      setReceiptMessage(ar ? 'تم تأكيد الاستلام وتحديث أرصدة المخزون.' : 'Receipt confirmed and stock balances updated.');
    } catch (err) { setReceiptMessage(err instanceof Error ? err.message : 'Unable to confirm receipt.'); }
    finally { setReceiptBusy(false); }
  };

  const backToWarehouses = () => { setSelectedWarehouse(null); setSelectedReceipt(null); setReceiptMessage(''); };
  const activeCount = items.filter(item => item.isActive).length;
  const inactiveCount = items.length - activeCount;

  if (!selectedWarehouse && inventoryArea === 'products') {
    return <CatalogPage language={language} onBack={() => setInventoryArea('warehouses')} />;
  }

  if (!selectedWarehouse) {
    return (
      <section className="inventory-module" dir={ar ? 'rtl' : 'ltr'}>
        <div className="inventory-module-header"><div><span className="inventory-eyebrow">{ar ? 'إدارة المخزون' : 'INVENTORY MANAGEMENT'}</span><h1>{ar ? 'المخازن' : 'Warehouses'}</h1><p>{ar ? 'اختاري مخزنًا لعرض البضاعة والأرصدة والتشغيلات وحركات الاستلام.' : 'Open a warehouse to inspect stock, batches, storage locations and receipts.'}</p></div><div className="inventory-header-actions">{canManageProducts&&<button type="button" className="inventory-primary" onClick={() => setInventoryArea('products')}><Package size={15}/>{ar ? 'إدارة المنتجات' : 'Manage products'}</button>}<button className="inventory-refresh" onClick={() => void loadWarehouses()} disabled={loading}><RefreshCw size={15}/>{ar ? 'تحديث' : 'Refresh'}</button></div></div>
        <div className="inventory-metrics"><article><span>{ar ? 'إجمالي المخازن' : 'Total Warehouses'}</span><strong>{loading ? '—' : items.length}</strong></article><article><span>{ar ? 'المخازن النشطة' : 'Active Warehouses'}</span><strong>{loading ? '—' : activeCount}</strong></article><article><span>{ar ? 'المخازن غير النشطة' : 'Inactive Warehouses'}</span><strong>{loading ? '—' : inactiveCount}</strong></article></div>
        <div className="inventory-directory"><div className="inventory-directory-header"><div><h2>{ar ? 'قائمة المخازن' : 'Warehouse Directory'}</h2><p>{ar ? 'اضغطي على فتح المخزن لمشاهدة محتوياته.' : 'Select a warehouse to view its contents.'}</p></div><label className="inventory-search"><Search size={15}/><input value={search} onChange={event => setSearch(event.target.value)} placeholder={ar ? 'ابحث عن مخزن...' : 'Search warehouses...'}/></label></div>
          {error && <div className="inventory-error" role="alert"><span>{error}</span><button onClick={() => void loadWarehouses()}>{ar ? 'إعادة المحاولة' : 'Retry'}</button></div>}
          {loading && items.length === 0 ? <div className="inventory-empty">{ar ? 'جاري تحميل البيانات...' : 'Loading warehouse data...'}</div> : !error && filteredItems.length === 0 ? <div className="inventory-empty"><WarehouseIcon size={28}/><p>{ar ? 'لا توجد مخازن مطابقة.' : 'No matching warehouses found.'}</p></div> : !error ? <div className="inventory-table-wrapper"><table className="inventory-table"><thead><tr><th>{ar ? 'الكود' : 'Code'}</th><th>{ar ? 'اسم المخزن' : 'Warehouse'}</th><th>{ar ? 'العنوان' : 'Address'}</th><th>{ar ? 'رقم المسؤول' : 'Manager ID'}</th><th>{ar ? 'الحالة' : 'Status'}</th><th>{ar ? 'التفاصيل' : 'Open'}</th></tr></thead><tbody>{filteredItems.map(item => <tr key={item.warehouseId}><td><span className="inventory-code">{item.code}</span></td><td><strong>{item.name}</strong></td><td>{item.address || '—'}</td><td>{item.managerUserId ?? '—'}</td><td><span className={`inventory-status ${item.isActive ? 'active' : 'inactive'}`}>{item.isActive ? (ar ? 'نشط' : 'Active') : (ar ? 'غير نشط' : 'Inactive')}</span></td><td><button className="inventory-open" onClick={() => openWarehouse(item)}>{ar ? 'فتح المخزن' : 'Open warehouse'} <span>›</span></button></td></tr>)}</tbody></table></div> : null}
          <div className="inventory-footer">{ar ? `عدد النتائج: ${filteredItems.length}` : `Showing ${filteredItems.length} of ${items.length} warehouses`}</div>
        </div>
      </section>
    );
  }

  const tabs: { id: DetailTab; label: string; icon: LucideIcon }[] = [
    { id: 'stock', label: ar ? 'الأرصدة والبضاعة' : 'Stock & Products', icon: Package },
    { id: 'batches', label: ar ? 'التشغيلات والصلاحية' : 'Batches & Expiry', icon: CalendarClock },
    { id: 'locations', label: ar ? 'أماكن التخزين' : 'Storage Locations', icon: MapPin },
    { id: 'receipts', label: ar ? 'إيصالات الاستلام' : 'Receiving', icon: ClipboardList },
  ];

  return (
    <section className="inventory-module" dir={ar ? 'rtl' : 'ltr'}>
      <div className="inventory-module-header"><div><button className="inventory-back" onClick={backToWarehouses}><ArrowLeft size={15}/>{ar ? 'كل المخازن' : 'All warehouses'}</button><span className="inventory-eyebrow">{selectedWarehouse.code}</span><h1>{selectedWarehouse.name}</h1><p>{selectedWarehouse.address || (ar ? 'محتويات المخزن وحركاته التشغيلية' : 'Warehouse stock and operations')}</p></div><div className="inventory-header-actions">{canManageProducts&&<button type="button" className="inventory-primary" onClick={() => { setSelectedWarehouse(null); setInventoryArea('products'); }}><Package size={15}/>{ar ? 'إدارة المنتجات' : 'Manage products'}</button>}<button className="inventory-refresh" onClick={() => void loadDetail()} disabled={detailLoading}><RefreshCw size={15}/>{ar ? 'تحديث البيانات' : 'Refresh data'}</button></div></div>
      <div className="inventory-detail-tabs">{tabs.map(item => { const Icon = item.icon; return <button key={item.id} className={tab === item.id ? 'selected' : ''} onClick={() => { setTab(item.id); setSelectedReceipt(null); setReceiptMessage(''); }}><Icon size={16}/>{item.label}</button>; })}</div>
      {detailError && <div className="inventory-error" role="alert"><span>{detailError}</span><button onClick={() => void loadDetail()}>{ar ? 'إعادة المحاولة' : 'Retry'}</button></div>}
      {detailLoading ? <div className="inventory-empty">{ar ? 'جاري تحميل البيانات...' : 'Loading...'}</div> : null}

      {!detailLoading && tab === 'stock' && <div className="inventory-directory"><div className="inventory-directory-header"><div><h2>{ar ? 'محتويات المخزن' : 'Warehouse Stock'}</h2><p>{ar ? 'الرصيد الفعلي والمحجوز والمتاح لكل وحدة وموقع وتشغيلة.' : 'On-hand, reserved and available quantities by item, location and batch.'}</p></div><strong>{stock.length} {ar ? 'سطر مخزون' : 'stock rows'}</strong></div>{stock.length ? <div className="inventory-table-wrapper"><table className="inventory-table"><thead><tr><th>{ar ? 'المنتج' : 'Product'}</th><th>{ar ? 'الوحدة' : 'Unit'}</th><th>{ar ? 'الموقع' : 'Location'}</th><th>{ar ? 'التشغيلة' : 'Batch'}</th><th>{ar ? 'الصلاحية' : 'Expiry'}</th><th>{ar ? 'الفعلي' : 'On hand'}</th><th>{ar ? 'المحجوز' : 'Reserved'}</th><th>{ar ? 'المتاح' : 'Available'}</th></tr></thead><tbody>{stock.map(row => <tr key={row.stockBalanceId}><td><strong>{row.productName}</strong><small>{row.productCode} · ID {row.productId}</small></td><td>{row.unitName}</td><td>{row.locationName}</td><td>{row.batchNumber || '—'}</td><td>{dateLabel(row.expiryDate, language)}{row.isExpired && <span className="inventory-status inactive">{ar ? 'منتهي' : 'Expired'}</span>}</td><td>{row.quantityOnHand}</td><td>{row.quantityReserved}</td><td><strong>{row.quantityAvailable}</strong></td></tr>)}</tbody></table></div> : <div className="inventory-empty">{ar ? 'لا توجد أرصدة مسجلة في هذا المخزن.' : 'No stock balances found in this warehouse.'}</div>}</div>}

      {!detailLoading && tab === 'batches' && <div className="inventory-directory"><div className="inventory-directory-header"><div><h2>{ar ? 'التشغيلات والصلاحية' : 'Batch & Expiry Tracking'}</h2><p>{ar ? 'حالة الصلاحية والكميات المتاحة حسب التشغيلة.' : 'Expiry status and stock quantities per batch.'}</p></div><strong>{batches.length} {ar ? 'تشغيلة' : 'batches'}</strong></div>{batches.length ? <div className="inventory-table-wrapper"><table className="inventory-table"><thead><tr><th>{ar ? 'المنتج' : 'Product'}</th><th>{ar ? 'رقم التشغيلة' : 'Batch'}</th><th>{ar ? 'الموقع' : 'Location'}</th><th>{ar ? 'الصلاحية' : 'Expiry date'}</th><th>{ar ? 'الحالة' : 'Status'}</th><th>{ar ? 'الكمية' : 'On hand'}</th><th>{ar ? 'المحجوز' : 'Reserved'}</th><th>{ar ? 'المتاح' : 'Available'}</th></tr></thead><tbody>{batches.map((row, index) => <tr key={`${row.batchId ?? 'none'}-${row.productId}-${row.locationId}-${index}`}><td><strong>{row.productName}</strong><small>{row.productCode}</small></td><td>{row.batchNumber || '—'}</td><td>{row.locationName}</td><td>{dateLabel(row.expiryDate, language)}</td><td><span className={`inventory-status ${row.expiryStatus === 'expired' ? 'inactive' : 'active'}`}>{row.expiryStatus}</span>{row.daysUntilExpiry !== null && <small>{row.daysUntilExpiry} {ar ? 'يوم' : 'days'}</small>}</td><td>{row.quantityOnHand} {row.unitName}</td><td>{row.quantityReserved}</td><td>{row.quantityAvailable}</td></tr>)}</tbody></table></div> : <div className="inventory-empty">{ar ? 'لا توجد تشغيلات مسجلة.' : 'No batches found.'}</div>}</div>}

      {!detailLoading && tab === 'locations' && <div className="inventory-directory"><div className="inventory-directory-header"><div><h2>{ar ? 'أماكن التخزين' : 'Storage Locations'}</h2><p>{ar ? 'المواقع المسجلة داخل المخزن.' : 'Storage locations configured for this warehouse.'}</p></div><strong>{locations.length} {ar ? 'موقع' : 'locations'}</strong></div>{locations.length ? <div className="inventory-table-wrapper"><table className="inventory-table"><thead><tr><th>{ar ? 'الكود' : 'Code'}</th><th>{ar ? 'الموقع' : 'Location'}</th><th>{ar ? 'الحالة' : 'Status'}</th></tr></thead><tbody>{locations.map(location => <tr key={location.locationId}><td><span className="inventory-code">{location.code}</span></td><td>{location.name}</td><td><span className={`inventory-status ${location.isActive ? 'active' : 'inactive'}`}>{location.isActive ? (ar ? 'نشط' : 'Active') : (ar ? 'غير نشط' : 'Inactive')}</span></td></tr>)}</tbody></table></div> : <div className="inventory-empty">{ar ? 'لا توجد مواقع تخزين.' : 'No storage locations found.'}</div>}</div>}

      {!detailLoading && tab === 'receipts' && <div className="inventory-directory"><div className="inventory-directory-header"><div><h2>{ar ? 'إيصالات الاستلام' : 'Warehouse Receipts'}</h2><p>{ar ? 'إنشاء إذن استلام، إضافة بنود، ثم التأكيد لتحديث المخزون.' : 'Create a receipt draft, add receipt lines, then confirm to update stock.'}</p></div><button className="inventory-primary" onClick={() => void openNewReceipt()}>{ar ? '+ إذن استلام جديد' : '+ New receipt'}</button></div>
        <div className="inventory-workflow-note">{ar ? 'لأن الباك لا يوفر حتى الآن قوائم الموردين والمستخدمين، أدخلي أرقامهم من سجلات قاعدة البيانات. يلزم اختيار موقع تخزين نشط.' : 'Supplier and user lookup APIs are not available yet. Enter their IDs from the database; choose an active storage location.'}</div>
        {receiptMessage && <div className="inventory-message" role="status">{receiptMessage}</div>}
        {showNewReceipt && <form className="inventory-form-grid" onSubmit={createReceipt}><label>{ar ? 'رقم المورد' : 'Supplier ID'}<input required type="number" min="1" value={supplierId} onChange={e => setSupplierId(e.target.value)}/></label><label>{ar ? 'المستخدم المستلم' : 'Received by (User ID)'}<input required type="number" min="1" value={actorUserId} onChange={e => setActorUserId(e.target.value)}/></label><label>{ar ? 'موقع التخزين' : 'Storage location'}<select required value={locationId} onChange={e => setLocationId(e.target.value)}><option value="">{ar ? 'اختاري الموقع' : 'Select location'}</option>{locations.length ? locations.map(location => <option key={location.locationId} value={location.locationId}>{location.code} — {location.name}</option>) : <option value="" disabled>{ar ? 'افتحي تبويب أماكن التخزين أولًا' : 'Load locations first'}</option>}</select></label><div className="inventory-form-actions"><button className="inventory-primary" disabled={receiptBusy || locations.length === 0}>{receiptBusy ? (ar ? 'جارٍ الحفظ...' : 'Saving...') : (ar ? 'إنشاء مسودة' : 'Create draft')}</button><button type="button" className="inventory-secondary" onClick={() => setShowNewReceipt(false)}>{ar ? 'إلغاء' : 'Cancel'}</button></div></form>}
        {receipts.length ? <div className="inventory-table-wrapper"><table className="inventory-table"><thead><tr><th>{ar ? 'إذن الاستلام' : 'Receipt'}</th><th>{ar ? 'المورد ID' : 'Supplier ID'}</th><th>{ar ? 'الموقع ID' : 'Location ID'}</th><th>{ar ? 'التاريخ' : 'Date'}</th><th>{ar ? 'الحالة' : 'Status'}</th><th>{ar ? 'فتح' : 'Open'}</th></tr></thead><tbody>{receipts.map(receipt => <tr key={receipt.receiptId}><td><strong>{receipt.receiptNumber}</strong><small>ID: {receipt.receiptId}</small></td><td>{receipt.supplierId}</td><td>{receipt.locationId}</td><td>{dateLabel(receipt.receivedAt, language)}</td><td><span className={`inventory-status ${receipt.status === 'CONFIRMED' ? 'active' : 'inactive'}`}>{receipt.status}</span></td><td><button className="inventory-open" onClick={() => void openReceipt(receipt)}>{ar ? 'التفاصيل' : 'Details'} ›</button></td></tr>)}</tbody></table></div> : <div className="inventory-empty">{ar ? 'لا توجد إيصالات استلام لهذا المخزن.' : 'No receipts for this warehouse.'}</div>}
        {selectedReceipt && <div className="inventory-receipt-detail"><div className="inventory-directory-header"><div><h3>{selectedReceipt.receiptNumber}</h3><p>{ar ? `إذن رقم ${selectedReceipt.receiptId} — الحالة: ${selectedReceipt.status}` : `Receipt ${selectedReceipt.receiptId} — ${selectedReceipt.status}`}</p></div>{selectedReceipt.status === 'DRAFT' && <button className="inventory-primary" onClick={() => void confirmReceipt()} disabled={receiptBusy || receiptLines.length === 0}>{ar ? 'تأكيد الاستلام' : 'Confirm receipt'}</button>}</div>
          {receiptLines.length > 0 && <div className="inventory-table-wrapper"><table className="inventory-table"><thead><tr><th>{ar ? 'المنتج' : 'Product'}</th><th>{ar ? 'الوحدة' : 'Unit'}</th><th>{ar ? 'الكمية' : 'Quantity'}</th><th>{ar ? 'مجاني' : 'Bonus'}</th><th>{ar ? 'سعر الشراء' : 'Purchase price'}</th><th>{ar ? 'الخصم' : 'Discount'}</th><th>{ar ? 'الصلاحية' : 'Expiry'}</th>{selectedReceipt.status === 'DRAFT' && <th>{ar ? 'الإجراءات' : 'Actions'}</th>}</tr></thead><tbody>{receiptLines.map(line => <tr key={line.receiptLineId}><td>{line.productName}<small>{line.productCode}</small></td><td>{line.unitName}</td><td>{line.quantity}</td><td>{line.bonusQuantity}</td><td>{line.purchasePrice}</td><td>{line.discount}</td><td>{dateLabel(line.expiryDate, language)}</td>{selectedReceipt.status === 'DRAFT' && <td><button type="button" className="inventory-open" onClick={() => editReceiptLine(line)}>{ar ? 'تعديل' : 'Edit'}</button> <button type="button" className="inventory-danger-link" onClick={() => void removeReceiptLine(line.receiptLineId)} disabled={receiptBusy}>{ar ? 'حذف' : 'Delete'}</button></td>}</tr>)}</tbody></table></div>}
          {selectedReceipt.status === 'DRAFT' && <form className="inventory-form-grid" onSubmit={addLine}><label>{ar ? 'المنتج' : 'Product'}<select required value={lineProductId} onChange={e => { const value = e.target.value; setLineProductId(value); const item = products.find(product => product.productId === Number(value)); setLineUnitId(item?.baseUnitId ? String(item.baseUnitId) : ''); }}><option value="">{ar ? 'اختاري منتجًا' : 'Select product'}</option>{products.map(product => <option key={product.productId} value={product.productId}>{product.productCode} — {product.name}</option>)}</select></label><label>{ar ? 'رقم الوحدة' : 'Unit ID'}<input required type="number" min="1" value={lineUnitId} onChange={e => setLineUnitId(e.target.value)} /></label><label>{ar ? 'الكمية' : 'Quantity'}<input required type="number" min="0.001" step="0.001" value={lineQuantity} onChange={e => setLineQuantity(e.target.value)}/></label><label>{ar ? 'كمية مجانية' : 'Bonus quantity'}<input type="number" min="0" step="0.001" value={lineBonus} onChange={e => setLineBonus(e.target.value)}/></label><label>{ar ? 'سعر الشراء للوحدة' : 'Purchase price / unit'}<input required type="number" min="0" step="0.000001" value={linePrice} onChange={e => setLinePrice(e.target.value)}/></label><label>{ar ? 'الخصم (مبلغ)' : 'Discount (amount)'}<input type="number" min="0" step="0.01" value={lineDiscount} onChange={e => setLineDiscount(e.target.value)}/></label><label>{ar ? 'تاريخ الصلاحية' : 'Expiry date'}<input type="date" value={lineExpiry} onChange={e => setLineExpiry(e.target.value)}/></label><label>{ar ? 'رقم تشغيلة المورد (اختياري)' : 'Supplier lot (optional)'}<input maxLength={100} value={lineSupplierLot} onChange={e => setLineSupplierLot(e.target.value)}/></label><label>{ar ? 'تاريخ الإنتاج' : 'Manufacture date'}<input type="date" value={lineManufactureDate} onChange={e => setLineManufactureDate(e.target.value)}/></label><div className="inventory-form-actions"><button className="inventory-primary" disabled={receiptBusy}>{editingLineId ? (ar ? 'حفظ التعديل' : 'Save changes') : (ar ? 'إضافة الصنف' : 'Add line')}</button>{editingLineId && <button type="button" className="inventory-secondary" onClick={() => { setEditingLineId(null); setLineProductId(''); setLineUnitId(''); }}> {ar ? 'إلغاء التعديل' : 'Cancel edit'}</button>}</div></form>}
        </div>}
      </div>}
    </section>
  );
}
