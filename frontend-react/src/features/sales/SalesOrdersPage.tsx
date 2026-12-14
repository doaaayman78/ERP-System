import { useCallback, useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { AlertCircle, CheckCircle2, ClipboardList, PackagePlus, RefreshCw, Search } from 'lucide-react';
import {
  addSalesOrderLine,
  allocateBackorders,
  cancelSalesOrder,
  confirmSalesOrder,
  createSalesOrder,
  fulfillSalesOrder,
  getProducts,
  getSalesOrder,
  getWarehouses,
  type CatalogProduct,
  type SalesOrder,
  type Warehouse,
} from '../../services/api';
import './sales.css';

interface Props { language: string }

export function SalesOrdersPage({ language }: Props) {
  const ar = language === 'ar';
  const [warehouses, setWarehouses] = useState<Warehouse[]>([]);
  const [products, setProducts] = useState<CatalogProduct[]>([]);
  const [customerId, setCustomerId] = useState('');
  const [warehouseId, setWarehouseId] = useState('');
  const [actorId, setActorId] = useState('');
  const [saleType, setSaleType] = useState('RETAIL');
  const [productId, setProductId] = useState('');
  const [quantity, setQuantity] = useState('1');
  const [orderIdInput, setOrderIdInput] = useState('');
  const [order, setOrder] = useState<SalesOrder | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [backorderWarehouseId, setBackorderWarehouseId] = useState('');

  const loadLookups = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      const [warehouseData, productData] = await Promise.all([
        getWarehouses(), getProducts({ limit: 200 }),
      ]);
      setWarehouses(warehouseData.filter(item => item.isActive));
      setProducts(productData.filter(item => item.isActive));
      if (!warehouseId && warehouseData.length) setWarehouseId(String(warehouseData.find(item => item.isActive)?.warehouseId ?? ''));
      if (!backorderWarehouseId && warehouseData.length) setBackorderWarehouseId(String(warehouseData.find(item => item.isActive)?.warehouseId ?? ''));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to load sales lookups.');
    } finally { setLoading(false); }
  }, [warehouseId, backorderWarehouseId]);

  useEffect(() => { void loadLookups(); }, [loadLookups]);

  const reloadOrder = async (id: number) => {
    const updated = await getSalesOrder(id);
    setOrder(updated);
    setOrderIdInput(String(updated.salesOrderId));
  };

  const createDraft = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setBusy(true); setError(''); setNotice('');
    try {
      const created = await createSalesOrder({
        customerId: Number(customerId), warehouseId: Number(warehouseId),
        saleType, createdBy: Number(actorId),
      });
      setOrder(created); setOrderIdInput(String(created.salesOrderId));
      setNotice(ar ? `تم إنشاء طلب البيع ${created.orderNumber} كمسودة.` : `Sales order ${created.orderNumber} created as a draft.`);
    } catch (err) { setError(err instanceof Error ? err.message : 'Unable to create sales order.'); }
    finally { setBusy(false); }
  };

  const loadOrder = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const id = Number(orderIdInput);
    if (!Number.isInteger(id) || id <= 0) { setError(ar ? 'أدخلي رقم طلب صحيح.' : 'Enter a valid sales order ID.'); return; }
    setBusy(true); setError(''); setNotice('');
    try { await reloadOrder(id); }
    catch (err) { setOrder(null); setError(err instanceof Error ? err.message : 'Unable to load sales order.'); }
    finally { setBusy(false); }
  };

  const addLine = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!order) return;
    const product = products.find(item => item.productId === Number(productId));
    if (!product?.baseUnitId) { setError(ar ? 'المنتج المحدد ليس له وحدة أساسية.' : 'Selected product has no base unit.'); return; }
    setBusy(true); setError(''); setNotice('');
    try {
      await addSalesOrderLine(order.salesOrderId, { productId: product.productId, unitId: product.baseUnitId, quantity: Number(quantity) });
      await reloadOrder(order.salesOrderId);
      setProductId(''); setQuantity('1');
      setNotice(ar ? 'تمت إضافة الصنف إلى الطلب.' : 'Product added to the order.');
    } catch (err) { setError(err instanceof Error ? err.message : 'Unable to add order line.'); }
    finally { setBusy(false); }
  };

  const confirmOrder = async () => {
    if (!order) return;
    setBusy(true); setError(''); setNotice('');
    try {
      const updated = await confirmSalesOrder(order.salesOrderId, Number(actorId));
      setOrder(updated);
      setNotice(ar ? 'تم تأكيد الطلب ومحاولة حجز الكميات المتاحة.' : 'Order confirmed; available stock has been reserved.');
    } catch (err) { setError(err instanceof Error ? err.message : 'Unable to confirm order.'); }
    finally { setBusy(false); }
  };

  const fulfillOrder = async () => {
    if (!order) return;
    const lines = order.lines
      .map(line => ({ salesOrderLineId: line.salesOrderLineId, quantity: Math.max(0, line.reservedQuantity - line.fulfilledQuantity) }))
      .filter(line => line.quantity > 0);
    if (!lines.length) { setError(ar ? 'لا توجد كميات محجوزة قابلة للتنفيذ.' : 'There are no reserved quantities available to fulfill.'); return; }
    setBusy(true); setError(''); setNotice('');
    try {
      const updated = await fulfillSalesOrder(order.salesOrderId, Number(actorId), lines);
      setOrder(updated);
      setNotice(ar ? 'تم تنفيذ الكميات المحجوزة.' : 'Reserved quantities fulfilled.');
    } catch (err) { setError(err instanceof Error ? err.message : 'Unable to fulfill order.'); }
    finally { setBusy(false); }
  };

  const cancelOrder = async () => {
    if (!order || !window.confirm(ar ? 'هل أنتِ متأكدة من إلغاء طلب البيع؟' : 'Cancel this sales order?')) return;
    setBusy(true); setError(''); setNotice('');
    try {
      const updated = await cancelSalesOrder(order.salesOrderId, Number(actorId));
      setOrder(updated);
      setNotice(ar ? 'تم إلغاء الطلب.' : 'Sales order cancelled.');
    } catch (err) { setError(err instanceof Error ? err.message : 'Unable to cancel order.'); }
    finally { setBusy(false); }
  };

  const runBackorderAllocation = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setBusy(true); setError(''); setNotice('');
    try {
      const result = await allocateBackorders({ warehouseId: Number(backorderWarehouseId), allocatedBy: Number(actorId) });
      setNotice(ar
        ? `تم تحديث ${result.ordersUpdated} طلب، وتخصيص ${result.linesAllocated} بند، وإنشاء ${result.reservationLinesCreated} حجز.`
        : `${result.ordersUpdated} orders updated; ${result.linesAllocated} lines allocated; ${result.reservationLinesCreated} reservation lines created.`);
      if (order) await reloadOrder(order.salesOrderId);
    } catch (err) { setError(err instanceof Error ? err.message : 'Unable to allocate backorders.'); }
    finally { setBusy(false); }
  };

  return (
    <section className="sales-page" dir={ar ? 'rtl' : 'ltr'}>
      <header className="sales-heading"><div><span className="sales-eyebrow">{ar ? 'إدارة المبيعات' : 'SALES MANAGEMENT'}</span><h1>{ar ? 'طلبات البيع' : 'Sales Orders'}</h1><p>{ar ? 'إنشاء الطلب، إضافة الأصناف، التأكيد والحجز، ثم تنفيذ المحجوز أو إلغاء الطلب.' : 'Create orders, add items, confirm reservations, fulfill reserved quantities or cancel.'}</p></div><button className="sales-refresh" onClick={() => void loadLookups()} disabled={loading}><RefreshCw size={15}/>{ar ? 'تحديث البيانات' : 'Refresh data'}</button></header>
      <div className="sales-note"><AlertCircle size={17}/><span>{ar ? 'لا توجد حاليًا APIs لقوائم العملاء أو المستخدمين أو استعراض كل الطلبات. لذلك إدخال Customer ID وUser ID يدوي مؤقتًا، ويمكن فتح طلب موجود برقم الطلب.' : 'Customer/user lookup and sales-order list APIs are not implemented yet. Enter their IDs manually for now; existing orders can be opened by ID.'}</span></div>
      {error && <div className="sales-error" role="alert">{error}</div>}
      {notice && <div className="sales-notice" role="status"><CheckCircle2 size={16}/>{notice}</div>}

      <div className="sales-grid">
        <section className="sales-card"><div className="sales-card-heading"><ClipboardList size={18}/><div><h2>{ar ? 'طلب بيع جديد' : 'Create sales order'}</h2><p>{ar ? 'إنشاء مسودة لعميل ومخزن محددين.' : 'Create a draft for a customer and warehouse.'}</p></div></div>
          <form className="sales-form" onSubmit={createDraft}><label>{ar ? 'رقم العميل' : 'Customer ID'}<input required min="1" type="number" value={customerId} onChange={e => setCustomerId(e.target.value)}/></label><label>{ar ? 'المخزن' : 'Warehouse'}<select required value={warehouseId} onChange={e => setWarehouseId(e.target.value)}><option value="">{ar ? 'اختاري مخزنًا' : 'Select warehouse'}</option>{warehouses.map(item => <option key={item.warehouseId} value={item.warehouseId}>{item.code} — {item.name}</option>)}</select></label><label>{ar ? 'نوع البيع' : 'Sale type'}<select value={saleType} onChange={e => setSaleType(e.target.value)}><option value="RETAIL">{ar ? 'قطاعي' : 'Retail'}</option><option value="WHOLESALE">{ar ? 'جملة' : 'Wholesale'}</option></select></label><label>{ar ? 'رقم المستخدم المنفذ' : 'Created by (User ID)'}<input required min="1" type="number" value={actorId} onChange={e => setActorId(e.target.value)}/></label><button className="sales-primary" disabled={busy || loading}>{ar ? 'إنشاء مسودة الطلب' : 'Create draft order'}</button></form>
        </section>
        <section className="sales-card"><div className="sales-card-heading"><Search size={18}/><div><h2>{ar ? 'فتح طلب موجود' : 'Open existing order'}</h2><p>{ar ? 'استخدمي رقم طلب البيع الموجود.' : 'Load an existing sales order by its ID.'}</p></div></div><form className="sales-form" onSubmit={loadOrder}><label>{ar ? 'رقم طلب البيع' : 'Sales order ID'}<input required min="1" type="number" value={orderIdInput} onChange={e => setOrderIdInput(e.target.value)}/></label><button className="sales-secondary" disabled={busy}>{ar ? 'فتح الطلب' : 'Load order'}</button></form></section>
      </div>

      {order && <section className="sales-card sales-order-card"><div className="sales-order-header"><div><span className="sales-eyebrow">{order.orderNumber}</span><h2>{order.customerName}</h2><p>{ar ? 'الطلب' : 'Order'} #{order.salesOrderId} · {order.warehouseName} · {order.saleType}</p></div><span className={`sales-status ${order.status.toLowerCase()}`}>{order.status}</span></div>
        <div className="sales-order-metrics"><article><span>{ar ? 'الإجمالي' : 'Total'}</span><strong>{order.total.toLocaleString()}</strong></article><article><span>{ar ? 'عدد الأصناف' : 'Lines'}</span><strong>{order.lines.length}</strong></article><article><span>{ar ? 'الكمية المطلوبة' : 'Requested'}</span><strong>{order.lines.reduce((sum, line) => sum + line.requestedQuantity, 0)}</strong></article><article><span>{ar ? 'الكمية المحجوزة' : 'Reserved'}</span><strong>{order.lines.reduce((sum, line) => sum + line.reservedQuantity, 0)}</strong></article></div>
        <div className="sales-table-wrap"><table className="sales-table"><thead><tr><th>{ar ? 'المنتج' : 'Product'}</th><th>{ar ? 'الوحدة' : 'Unit'}</th><th>{ar ? 'مطلوب' : 'Requested'}</th><th>{ar ? 'محجوز' : 'Reserved'}</th><th>{ar ? 'منفذ' : 'Fulfilled'}</th><th>{ar ? 'متبقي للحجز' : 'Backordered'}</th><th>{ar ? 'السعر' : 'Price'}</th><th>{ar ? 'الإجمالي' : 'Line total'}</th></tr></thead><tbody>{order.lines.map(line => <tr key={line.salesOrderLineId}><td><strong>{line.productName}</strong><small>{line.productCode}</small></td><td>{line.unitCode}</td><td>{line.requestedQuantity}</td><td>{line.reservedQuantity}</td><td>{line.fulfilledQuantity}</td><td>{line.backorderedQuantity}</td><td>{line.unitPrice.toLocaleString()}</td><td>{line.lineTotal.toLocaleString()}</td></tr>)}</tbody></table></div>
        {order.status === 'DRAFT' && <form className="sales-add-line" onSubmit={addLine}><div className="sales-card-heading"><PackagePlus size={18}/><div><h3>{ar ? 'إضافة صنف للطلب' : 'Add item to order'}</h3><p>{ar ? 'سيتم استخدام الوحدة الأساسية للمنتج.' : 'The product base unit will be used.'}</p></div></div><label>{ar ? 'المنتج' : 'Product'}<select required value={productId} onChange={e => setProductId(e.target.value)}><option value="">{ar ? 'اختاري منتجًا' : 'Select product'}</option>{products.map(product => <option key={product.productId} value={product.productId}>{product.productCode} — {product.name}</option>)}</select></label><label>{ar ? 'الكمية' : 'Quantity'}<input required type="number" min="0.001" step="0.001" value={quantity} onChange={e => setQuantity(e.target.value)}/></label><button className="sales-primary" disabled={busy}>{ar ? 'إضافة الصنف' : 'Add line'}</button></form>}
        <div className="sales-actions">{order.status === 'DRAFT' && <button className="sales-primary" onClick={() => void confirmOrder()} disabled={busy || !actorId}>{ar ? 'تأكيد وحجز الطلب' : 'Confirm & reserve'}</button>}{['CONFIRMED','PARTIALLY_RESERVED','RESERVED'].includes(order.status.toUpperCase()) && <button className="sales-primary" onClick={() => void fulfillOrder()} disabled={busy || !actorId}>{ar ? 'تنفيذ الكميات المحجوزة' : 'Fulfill reserved stock'}</button>}{!['CANCELLED','FULFILLED','REVERSED'].includes(order.status.toUpperCase()) && <button className="sales-danger" onClick={() => void cancelOrder()} disabled={busy || !actorId}>{ar ? 'إلغاء الطلب' : 'Cancel order'}</button>}<button className="sales-secondary" onClick={() => void reloadOrder(order.salesOrderId)} disabled={busy}>{ar ? 'إعادة تحميل' : 'Reload order'}</button></div>
      </section>}

      <section className="sales-card sales-backorder"><div className="sales-card-heading"><RefreshCw size={18}/><div><h2>{ar ? 'تخصيص الطلبات المعلقة' : 'Backorder allocation'}</h2><p>{ar ? 'تخصيص المخزون المتاح لأقدم طلبات الانتظار في المخزن.' : 'Allocate newly available stock to the oldest eligible backorders in a warehouse.'}</p></div></div><form className="sales-inline-form" onSubmit={runBackorderAllocation}><label>{ar ? 'المخزن' : 'Warehouse'}<select required value={backorderWarehouseId} onChange={e => setBackorderWarehouseId(e.target.value)}><option value="">{ar ? 'اختاري مخزنًا' : 'Select warehouse'}</option>{warehouses.map(item => <option key={item.warehouseId} value={item.warehouseId}>{item.code} — {item.name}</option>)}</select></label><button className="sales-secondary" disabled={busy || !actorId}>{ar ? 'تشغيل التخصيص FIFO' : 'Run FIFO allocation'}</button></form></section>
    </section>
  );
}
