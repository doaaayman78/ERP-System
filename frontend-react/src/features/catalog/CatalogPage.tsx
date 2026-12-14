import { useCallback, useEffect, useMemo, useState } from 'react';
import type { FormEvent } from 'react';
import {
  ArrowLeft, Barcode, Boxes, Check, ChevronRight, ClipboardList, Plus,
  RefreshCw, Search, Tag, Trash2, Truck, Warehouse, X,
} from 'lucide-react';
import {
  addProductBarcode,
  addProductUnit,
  createCatalogBrand,
  createCatalogCategory,
  createCatalogProduct,
  createCatalogUnit,
  deactivateProductBarcode,
  deactivateProductSupplier,
  deactivateProductUnit,
  getBrands,
  getCategories,
  getCatalogUnits,
  getInventoryExpiryAlerts,
  getInventoryMovements,
  getInventoryMwa,
  getInventoryMwaLedger,
  getProductDetail,
  getProducts,
  setProductCategories,
  updateCatalogProduct,
  updateProductBarcode,
  updateProductUnit,
  upsertProductSupplier,
  type CatalogBrand,
  type CatalogCategory,
  type CatalogProduct,
  type CatalogUnit,
  type InventoryExpiryAlert,
  type InventoryMwa,
  type InventoryMwaLedgerEntry,
  type InventoryStockMovement,
  type ProductBarcode,
  type ProductDetail,
  type ProductUnit,
  type ProductSupplier,
  type UpsertProductUnitPayload,
} from '../../services/api';
import './catalog.css';

interface Props {
  language: string;
  onBack?: () => void;
}

type DetailTab = 'general' | 'units' | 'barcodes' | 'categories' | 'suppliers' | 'movements' | 'mwa' | 'ledger' | 'expiry';
type LookupKind = 'brand' | 'category' | 'unit';

interface ProductFormState {
  productCode: string;
  name: string;
  brandId: string;
  baseUnitId: string;
  minimumStock: string;
  expiryRequired: boolean;
  isActive: boolean;
  categoryIds: number[];
  primaryBarcode: string;
  primaryBarcodeType: string;
}

const emptyForm: ProductFormState = {
  productCode: '', name: '', brandId: '', baseUnitId: '', minimumStock: '0',
  expiryRequired: true, isActive: true, categoryIds: [], primaryBarcode: '', primaryBarcodeType: 'OTHER',
};

const dt = (value: string | null | undefined, ar: boolean) => value
  ? new Date(value).toLocaleString(ar ? 'ar-EG' : 'en-GB')
  : '—';
const num = (value: number | null | undefined) => value == null ? '—' : value.toLocaleString(undefined, { maximumFractionDigits: 6 });

export function CatalogPage({ language, onBack }: Props) {
  const ar = language === 'ar';
  const [products, setProducts] = useState<CatalogProduct[]>([]);
  const [categories, setCategories] = useState<CatalogCategory[]>([]);
  const [brands, setBrands] = useState<CatalogBrand[]>([]);
  const [units, setUnits] = useState<CatalogUnit[]>([]);
  const [loading, setLoading] = useState(true);
  const [lookupsLoading, setLookupsLoading] = useState(true);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [searchDraft, setSearchDraft] = useState('');
  const [search, setSearch] = useState('');
  const [categoryFilter, setCategoryFilter] = useState('');
  const [brandFilter, setBrandFilter] = useState('');
  const [includeInactive, setIncludeInactive] = useState(false);
  const [selected, setSelected] = useState<ProductDetail | null>(null);
  const [detailTab, setDetailTab] = useState<DetailTab>('general');
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState('');
  const [showProductForm, setShowProductForm] = useState(false);
  const [editingProduct, setEditingProduct] = useState(false);
  const [form, setForm] = useState<ProductFormState>(emptyForm);
  const [busy, setBusy] = useState(false);
  const [lookupKind, setLookupKind] = useState<LookupKind | null>(null);
  const [lookupCode, setLookupCode] = useState('');
  const [lookupName, setLookupName] = useState('');
  const [unitDrafts, setUnitDrafts] = useState<Record<number, UpsertProductUnitPayload>>({});
  const [newProductUnitId, setNewProductUnitId] = useState('');
  const [newConversion, setNewConversion] = useState('1');
  const [newPurchaseDefault, setNewPurchaseDefault] = useState(false);
  const [newSalesDefault, setNewSalesDefault] = useState(false);
  const [newBarcode, setNewBarcode] = useState('');
  const [newBarcodeType, setNewBarcodeType] = useState('OTHER');
  const [newBarcodeUnitId, setNewBarcodeUnitId] = useState('');
  const [newBarcodePrimary, setNewBarcodePrimary] = useState(false);
  const [supplierId, setSupplierId] = useState('');
  const [supplierCode, setSupplierCode] = useState('');
  const [supplierName, setSupplierName] = useState('');
  const [supplierPrice, setSupplierPrice] = useState('');
  const [supplierLeadTime, setSupplierLeadTime] = useState('');
  const [supplierPreferred, setSupplierPreferred] = useState(false);
  const [movements, setMovements] = useState<InventoryStockMovement[]>([]);
  const [mwa, setMwa] = useState<InventoryMwa[]>([]);
  const [ledger, setLedger] = useState<InventoryMwaLedgerEntry[]>([]);
  const [expiry, setExpiry] = useState<InventoryExpiryAlert[]>([]);

  const loadLookups = useCallback(async () => {
    setLookupsLoading(true);
    try {
      const [categoryData, brandData, unitData] = await Promise.all([
        getCategories(), getBrands(), getCatalogUnits(),
      ]);
      setCategories(categoryData);
      setBrands(brandData);
      setUnits(unitData);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to load product lookups.');
    } finally {
      setLookupsLoading(false);
    }
  }, []);

  const loadProducts = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      setProducts(await getProducts({
        search, categoryId: categoryFilter ? Number(categoryFilter) : undefined,
        brandId: brandFilter ? Number(brandFilter) : undefined,
        includeInactive, limit: 200, offset: 0,
      }));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to load products.');
    } finally {
      setLoading(false);
    }
  }, [search, categoryFilter, brandFilter, includeInactive]);

  useEffect(() => { void loadLookups(); }, [loadLookups]);
  useEffect(() => { void loadProducts(); }, [loadProducts]);

  const loadSelected = useCallback(async (productId: number, tab: DetailTab = detailTab) => {
    setDetailLoading(true);
    setDetailError('');
    try {
      const [detailResult, movementResult, mwaResult, ledgerResult, expiryResult] = await Promise.allSettled([
        getProductDetail(productId),
        getInventoryMovements({ productId, limit: 100 }),
        getInventoryMwa({ productId, limit: 100 }),
        getInventoryMwaLedger({ productId, limit: 100 }),
        getInventoryExpiryAlerts({ productId, withinDays: 21, limit: 100 }),
      ]);
      if (detailResult.status === 'rejected') throw detailResult.reason;
      setSelected(detailResult.value);
      setForm(current => ({ ...current, categoryIds: detailResult.value.categories.map(category => category.categoryId) }));
      if (movementResult.status === 'fulfilled') setMovements(movementResult.value); else setMovements([]);
      if (mwaResult.status === 'fulfilled') setMwa(mwaResult.value); else setMwa([]);
      if (ledgerResult.status === 'fulfilled') setLedger(ledgerResult.value); else setLedger([]);
      if (expiryResult.status === 'fulfilled') setExpiry(expiryResult.value); else setExpiry([]);
      const failedInsights = [movementResult, mwaResult, ledgerResult, expiryResult].some(x => x.status === 'rejected');
      if (failedInsights) setDetailError(ar ? 'تم تحميل تفاصيل المنتج، لكن تعذر تحميل بعض بيانات الحركات أو التكلفة أو الصلاحية.' : 'Product details loaded, but one or more inventory insight lists could not be loaded.');
      setDetailTab(tab);
      setUnitDrafts(Object.fromEntries(detailResult.value.units.map(u => [u.productUnitId, {
        unitId: u.unitId, conversionFactor: u.conversionFactor,
        isDefaultPurchaseUnit: u.isDefaultPurchaseUnit, isDefaultSalesUnit: u.isDefaultSalesUnit,
      }])));
    } catch (err) {
      setDetailError(err instanceof Error ? err.message : 'Unable to load product details.');
    } finally {
      setDetailLoading(false);
    }
  }, [ar, detailTab]);

  const openProduct = (product: CatalogProduct) => {
    setNotice('');
    setSelected({ product, units: [], barcodes: [], categories: [], suppliers: [] });
    void loadSelected(product.productId, 'general');
  };

  const startCreate = () => {
    setForm(emptyForm);
    setEditingProduct(false);
    setShowProductForm(true);
    setNotice('');
  };

  const startEdit = () => {
    if (!selected) return;
    const p = selected.product;
    setForm({
      productCode: p.productCode, name: p.name, brandId: p.brandId ? String(p.brandId) : '',
      baseUnitId: p.baseUnitId ? String(p.baseUnitId) : '', minimumStock: String(p.minimumStock),
      expiryRequired: p.expiryRequired, isActive: p.isActive,
      categoryIds: selected.categories.map(c => c.categoryId), primaryBarcode: '', primaryBarcodeType: 'OTHER',
    });
    setEditingProduct(true);
    setShowProductForm(true);
  };

  const saveProduct = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setBusy(true); setNotice('');
    try {
      if (!form.brandId) throw new Error(ar ? 'اختاري العلامة التجارية.' : 'Select a brand.');
      if (editingProduct && selected) {
        await updateCatalogProduct(selected.product.productId, {
          productCode: form.productCode.trim(), name: form.name.trim(), brandId: Number(form.brandId),
          minimumStock: Number(form.minimumStock), expiryRequired: form.expiryRequired, isActive: form.isActive,
        });
        await setProductCategories(selected.product.productId, form.categoryIds, form.categoryIds[0] ?? null);
        await loadProducts();
        await loadSelected(selected.product.productId, 'general');
        setNotice(ar ? 'تم حفظ تعديلات المنتج.' : 'Product changes saved.');
      } else {
        if (!form.baseUnitId) throw new Error(ar ? 'اختاري الوحدة الأساسية.' : 'Select a base unit.');
        const created = await createCatalogProduct({
          productCode: form.productCode.trim(), name: form.name.trim(), brandId: Number(form.brandId),
          baseUnitId: Number(form.baseUnitId), minimumStock: Number(form.minimumStock),
          expiryRequired: form.expiryRequired, categoryIds: form.categoryIds,
          primaryCategoryId: form.categoryIds[0] ?? null,
          primaryBarcode: form.primaryBarcode.trim() || null, primaryBarcodeType: form.primaryBarcodeType,
        });
        setShowProductForm(false);
        await loadProducts();
        await loadSelected(created.productId, 'general');
        setNotice(ar ? `تم إنشاء المنتج بنجاح. رقم المنتج: ${created.productId}` : `Product created. Product ID: ${created.productId}`);
      }
      setShowProductForm(false);
    } catch (err) {
      setNotice(err instanceof Error ? err.message : (ar ? 'تعذر حفظ المنتج.' : 'Unable to save product.'));
    } finally {
      setBusy(false);
    }
  };

  const saveLookup = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!lookupKind) return;
    setBusy(true);
    try {
      if (lookupKind === 'brand') {
        const created = await createCatalogBrand({ code: lookupCode.trim(), name: lookupName.trim(), isActive: true });
        await loadLookups(); setForm(f => ({ ...f, brandId: String(created.brandId) }));
      } else if (lookupKind === 'category') {
        const created = await createCatalogCategory({ code: lookupCode.trim(), name: lookupName.trim(), isActive: true });
        await loadLookups(); setForm(f => ({ ...f, categoryIds: [...f.categoryIds, created.categoryId] }));
      } else {
        const created = await createCatalogUnit({ code: lookupCode.trim(), name: lookupName.trim(), isActive: true });
        await loadLookups(); setForm(f => ({ ...f, baseUnitId: String(created.unitId) }));
      }
      setLookupKind(null); setLookupCode(''); setLookupName('');
      setNotice(ar ? 'تمت إضافة البيانات الأساسية.' : 'Lookup value created.');
    } catch (err) {
      setNotice(err instanceof Error ? err.message : 'Unable to create lookup.');
    } finally { setBusy(false); }
  };

  const refreshSelected = () => {
    if (selected) void loadSelected(selected.product.productId, detailTab);
  };

  const saveUnit = async (unit: ProductUnit) => {
    if (!selected) return;
    const draft = unitDrafts[unit.productUnitId];
    if (!draft) return;
    setBusy(true);
    try {
      await updateProductUnit(selected.product.productId, unit.productUnitId, draft);
      await loadSelected(selected.product.productId, 'units');
      setNotice(ar ? 'تم تحديث إعدادات الوحدة.' : 'Unit settings updated.');
    } catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to update unit.'); }
    finally { setBusy(false); }
  };

  const addUnit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selected) return;
    setBusy(true);
    try {
      await addProductUnit(selected.product.productId, {
        unitId: Number(newProductUnitId), conversionFactor: Number(newConversion),
        isDefaultPurchaseUnit: newPurchaseDefault, isDefaultSalesUnit: newSalesDefault,
      });
      setNewProductUnitId(''); setNewConversion('1'); setNewPurchaseDefault(false); setNewSalesDefault(false);
      await loadSelected(selected.product.productId, 'units');
      await loadProducts();
      setNotice(ar ? 'تمت إضافة وحدة التحويل.' : 'Unit conversion added.');
    } catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to add unit.'); }
    finally { setBusy(false); }
  };

  const removeUnit = async (unit: ProductUnit) => {
    if (!selected || unit.isBaseUnit || !window.confirm(ar ? 'تعطيل وحدة المنتج؟ إذا كانت مستخدمة في حركات أو مستندات تاريخية سيرفض النظام التغيير.' : 'Deactivate this product unit? Historical usage may prevent this action.')) return;
    setBusy(true);
    try { await deactivateProductUnit(selected.product.productId, unit.productUnitId); await loadSelected(selected.product.productId, 'units'); await loadProducts(); }
    catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to deactivate unit.'); }
    finally { setBusy(false); }
  };

  const addBarcode = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selected) return;
    setBusy(true);
    try {
      await addProductBarcode(selected.product.productId, {
        productUnitId: newBarcodeUnitId ? Number(newBarcodeUnitId) : null,
        barcode: newBarcode.trim(), barcodeType: newBarcodeType, isPrimary: newBarcodePrimary,
      });
      setNewBarcode(''); setNewBarcodeUnitId(''); setNewBarcodePrimary(false);
      await loadSelected(selected.product.productId, 'barcodes'); await loadProducts();
      setNotice(ar ? 'تمت إضافة الباركود.' : 'Barcode added.');
    } catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to add barcode.'); }
    finally { setBusy(false); }
  };

  const makePrimaryBarcode = async (barcode: ProductBarcode) => {
    if (!selected) return;
    setBusy(true);
    try {
      await updateProductBarcode(selected.product.productId, barcode.productBarcodeId, {
        productUnitId: barcode.productUnitId, barcode: barcode.barcode,
        barcodeType: barcode.barcodeType, isPrimary: true,
      });
      await loadSelected(selected.product.productId, 'barcodes'); await loadProducts();
    } catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to update barcode.'); }
    finally { setBusy(false); }
  };

  const removeBarcode = async (barcode: ProductBarcode) => {
    if (!selected || !window.confirm(ar ? 'تعطيل هذا الباركود؟' : 'Deactivate this barcode?')) return;
    setBusy(true);
    try { await deactivateProductBarcode(selected.product.productId, barcode.productBarcodeId); await loadSelected(selected.product.productId, 'barcodes'); await loadProducts(); }
    catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to deactivate barcode.'); }
    finally { setBusy(false); }
  };

  const saveCategories = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selected) return;
    const ids = form.categoryIds;
    setBusy(true);
    try {
      await setProductCategories(selected.product.productId, ids, ids[0] ?? null);
      await loadSelected(selected.product.productId, 'categories'); await loadProducts();
      setNotice(ar ? 'تم تحديث تصنيفات المنتج.' : 'Product categories updated.');
    } catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to update categories.'); }
    finally { setBusy(false); }
  };

  const addSupplier = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selected) return;
    setBusy(true);
    try {
      await upsertProductSupplier(selected.product.productId, {
        supplierId: Number(supplierId), supplierProductCode: supplierCode.trim() || null,
        supplierProductName: supplierName.trim() || null, lastPurchasePrice: supplierPrice ? Number(supplierPrice) : null,
        leadTimeDays: supplierLeadTime ? Number(supplierLeadTime) : null, isPreferred: supplierPreferred, isActive: true,
      });
      setSupplierId(''); setSupplierCode(''); setSupplierName(''); setSupplierPrice(''); setSupplierLeadTime(''); setSupplierPreferred(false);
      await loadSelected(selected.product.productId, 'suppliers'); await loadProducts();
      setNotice(ar ? 'تم ربط المورد بالمنتج.' : 'Supplier linked to product.');
    } catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to link supplier.'); }
    finally { setBusy(false); }
  };

  const removeSupplier = async (supplier: ProductSupplier) => {
    if (!selected || !window.confirm(ar ? 'تعطيل ربط المورد بالمنتج؟' : 'Deactivate this supplier-product link?')) return;
    setBusy(true);
    try { await deactivateProductSupplier(selected.product.productId, supplier.supplierProductId); await loadSelected(selected.product.productId, 'suppliers'); await loadProducts(); }
    catch (err) { setNotice(err instanceof Error ? err.message : 'Unable to deactivate supplier link.'); }
    finally { setBusy(false); }
  };

  const availableUnits = useMemo(() => units.filter(u => u.isActive && !selected?.units.some(pu => pu.unitId === u.unitId)), [units, selected]);
  const expiryLabel = (required: boolean) => required ? (ar ? 'مطلوب' : 'Required') : (ar ? 'غير مطلوب' : 'Not required');

  const tabs: { id: DetailTab; label: string; icon: typeof Boxes }[] = [
    { id: 'general', label: ar ? 'البيانات' : 'Details', icon: Boxes },
    { id: 'units', label: ar ? 'الوحدات' : 'Units', icon: Boxes },
    { id: 'barcodes', label: ar ? 'الباركود' : 'Barcodes', icon: Barcode },
    { id: 'categories', label: ar ? 'التصنيفات' : 'Categories', icon: Tag },
    { id: 'suppliers', label: ar ? 'الموردون' : 'Suppliers', icon: Truck },
    { id: 'movements', label: ar ? 'الحركات' : 'Movements', icon: ClipboardList },
    { id: 'mwa', label: 'MWA', icon: Warehouse },
    { id: 'ledger', label: ar ? 'سجل التكلفة' : 'Cost ledger', icon: ClipboardList },
    { id: 'expiry', label: ar ? 'الصلاحية' : 'Expiry', icon: Tag },
  ];

  return (
    <section className="catalog-page" dir={ar ? 'rtl' : 'ltr'}>
      <div className="catalog-heading">
        <div>
          {onBack && <button type="button" className="catalog-back" onClick={onBack}><ArrowLeft size={15}/>{ar ? 'العودة للمخازن' : 'Back to warehouses'}</button>}
          <span className="catalog-eyebrow">{ar ? 'إدارة المخزون والمنتجات' : 'INVENTORY / PRODUCT MASTER'}</span>
          <h1>{ar ? 'إدارة المنتجات' : 'Product Management'}</h1>
          <p>{ar ? 'إنشاء المنتجات وإدارة الوحدات والباركود والتصنيفات والموردين ومتابعة حركتها وتكلفتها.' : 'Create products, configure units and barcodes, manage suppliers, and inspect inventory history and valuation.'}</p>
        </div>
        <div className="catalog-heading-actions">
          <button type="button" className="catalog-refresh" onClick={() => { void loadProducts(); void loadLookups(); }} disabled={loading || lookupsLoading}><RefreshCw size={15}/>{ar ? 'تحديث' : 'Refresh'}</button>
          <button type="button" className="catalog-primary" onClick={startCreate}><Plus size={16}/>{ar ? 'إضافة منتج' : 'Add product'}</button>
        </div>
      </div>

      <div className="catalog-stats">
        <article><span>{ar ? 'المنتجات المعروضة' : 'Products'}</span><strong>{loading ? '—' : products.length}</strong></article>
        <article><span>{ar ? 'التصنيفات' : 'Categories'}</span><strong>{lookupsLoading ? '—' : categories.length}</strong></article>
        <article><span>{ar ? 'العلامات التجارية' : 'Brands'}</span><strong>{lookupsLoading ? '—' : brands.length}</strong></article>
      </div>

      {notice && !selected && <div className="catalog-notice" role="status">{notice}</div>}
      {error && <div className="catalog-error" role="alert">{error}<button type="button" onClick={() => void loadProducts()}>{ar ? 'إعادة المحاولة' : 'Retry'}</button></div>}

      <section className="catalog-panel">
        <div className="catalog-panel-heading">
          <div><h2>{ar ? 'دليل المنتجات' : 'Product directory'}</h2><p>{ar ? 'اختاري منتجًا لفتح التفاصيل وإدارة بياناته.' : 'Open a product to manage its master data and inventory insights.'}</p></div>
          <div className="catalog-source"><span/>{ar ? 'متصل بقاعدة البيانات' : 'Live API'}</div>
        </div>
        <form className="catalog-filters" onSubmit={e => { e.preventDefault(); setSearch(searchDraft.trim()); }}>
          <label className="catalog-search"><Search size={16}/><input value={searchDraft} onChange={e => setSearchDraft(e.target.value)} placeholder={ar ? 'ابحث بالاسم أو الكود أو الباركود...' : 'Search name, SKU or barcode...'}/></label>
          <select value={categoryFilter} onChange={e => setCategoryFilter(e.target.value)}><option value="">{ar ? 'كل التصنيفات' : 'All categories'}</option>{categories.map(c => <option key={c.categoryId} value={c.categoryId}>{c.name}</option>)}</select>
          <select value={brandFilter} onChange={e => setBrandFilter(e.target.value)}><option value="">{ar ? 'كل الماركات' : 'All brands'}</option>{brands.map(b => <option key={b.brandId} value={b.brandId}>{b.name}</option>)}</select>
          <label className="catalog-inactive-toggle"><input type="checkbox" checked={includeInactive} onChange={e => setIncludeInactive(e.target.checked)}/>{ar ? 'إظهار غير النشط' : 'Include inactive'}</label>
          <button className="catalog-apply" type="submit">{ar ? 'بحث' : 'Search'}</button>
        </form>
        {loading ? <div className="catalog-empty">{ar ? 'جاري تحميل المنتجات...' : 'Loading products...'}</div> : products.length === 0 ? <div className="catalog-empty">{ar ? 'لا توجد منتجات مطابقة.' : 'No products found.'}</div> : (
          <div className="catalog-table-wrapper"><table className="catalog-table"><thead><tr><th>{ar ? 'المنتج' : 'Product'}</th><th>{ar ? 'الكود' : 'SKU'}</th><th>{ar ? 'التصنيفات' : 'Categories'}</th><th>{ar ? 'الماركة' : 'Brand'}</th><th>{ar ? 'الوحدة الأساسية' : 'Base unit'}</th><th>{ar ? 'الحد الأدنى' : 'Minimum'}</th><th>{ar ? 'الصلاحية' : 'Expiry'}</th><th>{ar ? 'الحالة' : 'Status'}</th><th/></tr></thead><tbody>{products.map(p => <tr key={p.productId}>
            <td><button type="button" className="catalog-product-name catalog-product-open" onClick={() => openProduct(p)}>{p.name}</button><small>ID: {p.productId}</small></td>
            <td><span className="catalog-code">{p.productCode}</span>{p.barcode && <small>{p.barcode}</small>}</td>
            <td>{p.categoryNames.join('، ') || '—'}</td><td>{p.brandName || '—'}</td><td>{p.baseUnitName || '—'}</td><td>{num(p.minimumStock)}</td><td>{expiryLabel(p.expiryRequired)}</td><td><span className={`catalog-expiry ${p.isActive ? 'required' : ''}`}>{p.isActive ? (ar ? 'نشط' : 'Active') : (ar ? 'غير نشط' : 'Inactive')}</span></td>
            <td><button type="button" className="catalog-open" onClick={() => openProduct(p)}>{ar ? 'فتح' : 'Open'} <ChevronRight size={14}/></button></td>
          </tr>)}</tbody></table></div>
        )}
        <div className="catalog-footer">{ar ? `عدد المنتجات: ${products.length}` : `Showing ${products.length} products`}</div>
      </section>

      {selected && <div className="catalog-modal-backdrop" role="presentation" onClick={() => setSelected(null)}>
        <section className="catalog-manager-modal" role="dialog" aria-modal="true" onClick={e => e.stopPropagation()}>
          <div className="catalog-manager-header">
            <div><span className="catalog-eyebrow">{selected.product.productCode} · ID {selected.product.productId}</span><h2>{selected.product.name}</h2><p>{selected.product.brandName || '—'} · {selected.product.baseUnitName || '—'}</p></div>
            <div className="catalog-heading-actions"><button type="button" className="catalog-secondary" onClick={startEdit}>{ar ? 'تعديل المنتج' : 'Edit product'}</button><button type="button" className="catalog-icon-button" onClick={() => setSelected(null)} aria-label="Close"><X size={18}/></button></div>
          </div>
          <nav className="catalog-detail-tabs">{tabs.map(t => { const Icon = t.icon; return <button key={t.id} type="button" className={detailTab === t.id ? 'selected' : ''} onClick={() => setDetailTab(t.id)}><Icon size={14}/>{t.label}</button>; })}</nav>
          {detailLoading && <div className="catalog-empty">{ar ? 'جاري تحميل التفاصيل...' : 'Loading product data...'}</div>}
          {detailError && <div className="catalog-notice">{detailError}</div>}
          {!detailLoading && detailTab === 'general' && <div className="catalog-detail-grid">
            <article><span>{ar ? 'رقم المنتج' : 'Product ID'}</span><strong>{selected.product.productId}</strong></article>
            <article><span>{ar ? 'الكود' : 'SKU'}</span><strong>{selected.product.productCode}</strong></article>
            <article><span>{ar ? 'العلامة التجارية' : 'Brand'}</span><strong>{selected.product.brandName || '—'}</strong></article>
            <article><span>{ar ? 'الوحدة الأساسية' : 'Base unit'}</span><strong>{selected.product.baseUnitName || '—'}</strong></article>
            <article><span>{ar ? 'الحد الأدنى' : 'Minimum stock'}</span><strong>{num(selected.product.minimumStock)}</strong></article>
            <article><span>{ar ? 'تتبع الصلاحية' : 'Expiry tracking'}</span><strong>{expiryLabel(selected.product.expiryRequired)}</strong></article>
            <article><span>{ar ? 'الوحدات المعرفة' : 'Configured units'}</span><strong>{selected.units.length}</strong></article>
            <article><span>{ar ? 'الباركودات النشطة' : 'Active barcodes'}</span><strong>{selected.barcodes.filter(x => x.isActive).length}</strong></article>
            <article><span>{ar ? 'الموردون النشطون' : 'Active suppliers'}</span><strong>{selected.suppliers.filter(x => x.isActive).length}</strong></article>
            <article><span>{ar ? 'التاريخ' : 'Created at'}</span><strong>{dt(selected.product.createdAt, ar)}</strong></article>
          </div>}
          {!detailLoading && detailTab === 'units' && <div className="catalog-section-content">
            <h3>{ar ? 'وحدات المنتج ومعاملات التحويل' : 'Product units & conversion factors'}</h3>
            <div className="catalog-table-wrapper"><table className="catalog-table"><thead><tr><th>{ar ? 'الوحدة' : 'Unit'}</th><th>{ar ? 'معامل التحويل إلى الوحدة الأساسية' : 'Conversion to base'}</th><th>{ar ? 'شراء افتراضي' : 'Default purchase'}</th><th>{ar ? 'بيع افتراضي' : 'Default sale'}</th><th>{ar ? 'إجراءات' : 'Actions'}</th></tr></thead><tbody>{selected.units.map(u => { const draft = unitDrafts[u.productUnitId] || { unitId: u.unitId, conversionFactor: u.conversionFactor, isDefaultPurchaseUnit: u.isDefaultPurchaseUnit, isDefaultSalesUnit: u.isDefaultSalesUnit }; return <tr key={u.productUnitId}><td><strong>{u.unitName}</strong><small>{u.unitCode}{u.isBaseUnit ? (ar ? ' · أساسية' : ' · Base') : ''}</small></td><td>{u.isBaseUnit ? '1' : <input className="catalog-small-input" type="number" min="0.000001" step="0.000001" value={draft.conversionFactor} onChange={e => setUnitDrafts(old => ({ ...old, [u.productUnitId]: { ...draft, conversionFactor: Number(e.target.value) } }))}/>}</td><td><input type="checkbox" checked={draft.isDefaultPurchaseUnit} onChange={e => setUnitDrafts(old => ({ ...old, [u.productUnitId]: { ...draft, isDefaultPurchaseUnit: e.target.checked } }))}/></td><td><input type="checkbox" checked={draft.isDefaultSalesUnit} onChange={e => setUnitDrafts(old => ({ ...old, [u.productUnitId]: { ...draft, isDefaultSalesUnit: e.target.checked } }))}/></td><td>{!u.isBaseUnit && <><button type="button" className="catalog-link" disabled={busy} onClick={() => void saveUnit(u)}>{ar ? 'حفظ' : 'Save'}</button> <button type="button" className="catalog-link danger" disabled={busy} onClick={() => void removeUnit(u)}>{ar ? 'تعطيل' : 'Deactivate'}</button></>}</td></tr>; })}</tbody></table></div>
            <form className="catalog-inline-form" onSubmit={addUnit}><label>{ar ? 'وحدة إضافية' : 'Additional unit'}<select required value={newProductUnitId} onChange={e => setNewProductUnitId(e.target.value)}><option value="">{ar ? 'اختاري وحدة' : 'Select unit'}</option>{availableUnits.map(u => <option key={u.unitId} value={u.unitId}>{u.name} ({u.code})</option>)}</select></label><label>{ar ? 'معامل التحويل' : 'Conversion factor'}<input required type="number" min="0.000001" step="0.000001" value={newConversion} onChange={e => setNewConversion(e.target.value)}/></label><label className="catalog-check-label"><input type="checkbox" checked={newPurchaseDefault} onChange={e => setNewPurchaseDefault(e.target.checked)}/>{ar ? 'وحدة الشراء الافتراضية' : 'Default purchase'}</label><label className="catalog-check-label"><input type="checkbox" checked={newSalesDefault} onChange={e => setNewSalesDefault(e.target.checked)}/>{ar ? 'وحدة البيع الافتراضية' : 'Default sale'}</label><button className="catalog-primary" disabled={busy || !newProductUnitId}><Plus size={14}/>{ar ? 'إضافة وحدة' : 'Add unit'}</button></form>
          </div>}
          {!detailLoading && detailTab === 'barcodes' && <div className="catalog-section-content">
            <h3>{ar ? 'الباركودات المرتبطة بالمنتج ووحداته' : 'Product and unit barcodes'}</h3>
            <div className="catalog-table-wrapper"><table className="catalog-table"><thead><tr><th>Barcode</th><th>{ar ? 'النوع' : 'Type'}</th><th>{ar ? 'الوحدة' : 'Unit'}</th><th>{ar ? 'أساسي' : 'Primary'}</th><th>{ar ? 'الحالة' : 'Status'}</th><th/></tr></thead><tbody>{selected.barcodes.map(b => <tr key={b.productBarcodeId}><td><code>{b.barcode}</code></td><td>{b.barcodeType}</td><td>{selected.units.find(u => u.productUnitId === b.productUnitId)?.unitName || '—'}</td><td>{b.isPrimary ? '✓' : '—'}</td><td>{b.isActive ? (ar ? 'نشط' : 'Active') : (ar ? 'غير نشط' : 'Inactive')}</td><td>{b.isActive && <><button type="button" className="catalog-link" disabled={busy || b.isPrimary} onClick={() => void makePrimaryBarcode(b)}>{ar ? 'جعله أساسيًا' : 'Make primary'}</button> <button type="button" className="catalog-link danger" disabled={busy} onClick={() => void removeBarcode(b)}>{ar ? 'تعطيل' : 'Deactivate'}</button></>}</td></tr>)}</tbody></table></div>
            <form className="catalog-inline-form" onSubmit={addBarcode}><label>{ar ? 'قيمة الباركود' : 'Barcode value'}<input required maxLength={100} value={newBarcode} onChange={e => setNewBarcode(e.target.value)}/></label><label>{ar ? 'النوع' : 'Type'}<select value={newBarcodeType} onChange={e => setNewBarcodeType(e.target.value)}><option>OTHER</option><option>EAN13</option><option>EAN8</option><option>UPC</option><option>INTERNAL</option></select></label><label>{ar ? 'وحدة المنتج' : 'Product unit'}<select value={newBarcodeUnitId} onChange={e => setNewBarcodeUnitId(e.target.value)}><option value="">{ar ? 'بدون تحديد وحدة' : 'No unit selected'}</option>{selected.units.map(u => <option key={u.productUnitId} value={u.productUnitId}>{u.unitName}</option>)}</select></label><label className="catalog-check-label"><input type="checkbox" checked={newBarcodePrimary} onChange={e => setNewBarcodePrimary(e.target.checked)}/>{ar ? 'باركود أساسي' : 'Primary barcode'}</label><button className="catalog-primary" disabled={busy || !newBarcode.trim()}><Plus size={14}/>{ar ? 'إضافة باركود' : 'Add barcode'}</button></form>
          </div>}
          {!detailLoading && detailTab === 'categories' && <form className="catalog-section-content" onSubmit={saveCategories}><h3>{ar ? 'تصنيفات المنتج (يمكن اختيار أكثر من تصنيف)' : 'Product categories (multiple allowed)'}</h3><div className="catalog-choice-grid">{categories.filter(c => c.isActive).map(c => <label key={c.categoryId}><input type="checkbox" checked={form.categoryIds.includes(c.categoryId)} onChange={e => setForm(f => ({ ...f, categoryIds: e.target.checked ? [...f.categoryIds, c.categoryId] : f.categoryIds.filter(id => id !== c.categoryId) }))}/><span>{c.name}</span></label>)}</div><button className="catalog-primary" disabled={busy}>{ar ? 'حفظ التصنيفات' : 'Save categories'}</button></form>}
          {!detailLoading && detailTab === 'suppliers' && <div className="catalog-section-content"><h3>{ar ? 'الموردون المرتبطون بالمنتج' : 'Suppliers linked to this product'}</h3><div className="catalog-table-wrapper"><table className="catalog-table"><thead><tr><th>{ar ? 'المورد' : 'Supplier'}</th><th>{ar ? 'كود المورد' : 'Supplier SKU'}</th><th>{ar ? 'آخر سعر شراء' : 'Last purchase price'}</th><th>{ar ? 'مدة التوريد' : 'Lead time'}</th><th>{ar ? 'مفضل' : 'Preferred'}</th><th/></tr></thead><tbody>{selected.suppliers.map(s => <tr key={s.supplierProductId}><td>{s.supplierName}<small>ID: {s.supplierId}</small></td><td>{s.supplierProductCode || '—'}</td><td>{num(s.lastPurchasePrice)}</td><td>{s.leadTimeDays ?? '—'}</td><td>{s.isPreferred ? '✓' : '—'}</td><td>{s.isActive && <button type="button" className="catalog-link danger" disabled={busy} onClick={() => void removeSupplier(s)}>{ar ? 'تعطيل الربط' : 'Deactivate link'}</button>}</td></tr>)}</tbody></table></div><div className="catalog-workflow-note">{ar ? 'لا توجد حاليًا API لقائمة الموردين؛ أدخلي رقم المورد النشط من سجله.' : 'Supplier directory API is not available yet. Enter the ID of an existing active supplier.'}</div><form className="catalog-inline-form" onSubmit={addSupplier}><label>{ar ? 'رقم المورد' : 'Supplier ID'}<input required type="number" min="1" value={supplierId} onChange={e => setSupplierId(e.target.value)}/></label><label>{ar ? 'كود المنتج لدى المورد' : 'Supplier product code'}<input value={supplierCode} onChange={e => setSupplierCode(e.target.value)}/></label><label>{ar ? 'اسم المنتج لدى المورد' : 'Supplier product name'}<input value={supplierName} onChange={e => setSupplierName(e.target.value)}/></label><label>{ar ? 'آخر سعر شراء' : 'Last purchase price'}<input type="number" min="0" step="0.000001" value={supplierPrice} onChange={e => setSupplierPrice(e.target.value)}/></label><label>{ar ? 'مدة التوريد بالأيام' : 'Lead time days'}<input type="number" min="0" step="1" value={supplierLeadTime} onChange={e => setSupplierLeadTime(e.target.value)}/></label><label className="catalog-check-label"><input type="checkbox" checked={supplierPreferred} onChange={e => setSupplierPreferred(e.target.checked)}/>{ar ? 'المورد المفضل' : 'Preferred supplier'}</label><button className="catalog-primary" disabled={busy || !supplierId}><Plus size={14}/>{ar ? 'ربط المورد' : 'Link supplier'}</button></form></div>}
          {!detailLoading && detailTab === 'movements' && <div className="catalog-section-content"><h3>{ar ? 'سجل حركة المنتج' : 'Product movement history'}</h3>{movements.length ? <div className="catalog-table-wrapper"><table className="catalog-table"><thead><tr><th>{ar ? 'التاريخ' : 'Date'}</th><th>{ar ? 'المخزن' : 'Warehouse'}</th><th>{ar ? 'نوع الحركة' : 'Type'}</th><th>{ar ? 'الكمية' : 'Quantity delta'}</th><th>{ar ? 'التشغيلة' : 'Batch'}</th><th>{ar ? 'المصدر' : 'Reference'}</th></tr></thead><tbody>{movements.map(m => <tr key={m.movementId}><td>{dt(m.occurredAt, ar)}</td><td>{m.warehouseName}</td><td>{m.movementType}</td><td>{num(m.quantityDelta)} {m.unitName}</td><td>{m.batchNumber || '—'}</td><td>{m.referenceType || '—'} {m.referenceId || ''}</td></tr>)}</tbody></table></div> : <div className="catalog-empty">{ar ? 'لا توجد حركات مسجلة لهذا المنتج.' : 'No stock movements for this product.'}</div>}</div>}
          {!detailLoading && detailTab === 'mwa' && <div className="catalog-section-content"><h3>{ar ? 'متوسط التكلفة المرجح لكل مخزن' : 'Moving weighted average by warehouse'}</h3>{mwa.length ? <div className="catalog-table-wrapper"><table className="catalog-table"><thead><tr><th>{ar ? 'المخزن' : 'Warehouse'}</th><th>{ar ? 'الرصيد' : 'On hand'}</th><th>{ar ? 'الوحدة الأساسية' : 'Base unit'}</th><th>{ar ? 'متوسط تكلفة الوحدة' : 'Average unit cost'}</th><th>{ar ? 'قيمة المخزون' : 'Inventory value'}</th><th>{ar ? 'آخر تحديث' : 'Updated'}</th></tr></thead><tbody>{mwa.map(m => <tr key={m.warehouseId}><td>{m.warehouseName}</td><td>{num(m.quantityOnHand)}</td><td>{m.baseUnitName}</td><td>{num(m.averageUnitCost)} EGP</td><td>{num(m.inventoryValue)} EGP</td><td>{dt(m.updatedAt, ar)}</td></tr>)}</tbody></table></div> : <div className="catalog-empty">{ar ? 'لا توجد بيانات تقييم تكلفة لهذا المنتج في المخازن.' : 'No valuation state exists for this product yet.'}</div>}</div>}
          {!detailLoading && detailTab === 'ledger' && <div className="catalog-section-content"><h3>{ar ? 'سجل تكلفة المخزون (غير قابل للتعديل)' : 'Append-only inventory cost ledger'}</h3>{ledger.length ? <div className="catalog-table-wrapper"><table className="catalog-table"><thead><tr><th>{ar ? 'التاريخ' : 'Date'}</th><th>{ar ? 'المخزن' : 'Warehouse'}</th><th>{ar ? 'نوع القيد' : 'Entry type'}</th><th>{ar ? 'تغير الكمية' : 'Quantity delta'}</th><th>{ar ? 'تكلفة الوحدة' : 'Unit cost'}</th><th>{ar ? 'تغير القيمة' : 'Value delta'}</th><th>{ar ? 'متوسط التكلفة بعد الحركة' : 'Average cost after'}</th><th>{ar ? 'المصدر' : 'Reference'}</th></tr></thead><tbody>{ledger.map(x => <tr key={x.mwaCostEntryId}><td>{dt(x.createdAt, ar)}</td><td>{x.warehouseName}</td><td>{x.entryType}</td><td>{num(x.quantityDelta)}</td><td>{num(x.unitCost)} EGP</td><td>{num(x.valueDelta)} EGP</td><td>{num(x.averageUnitCostAfter)} EGP</td><td>{x.referenceType} {x.referenceId}</td></tr>)}</tbody></table></div> : <div className="catalog-empty">{ar ? 'لا توجد قيود تكلفة لهذا المنتج.' : 'No cost ledger entries for this product.'}</div>}</div>}
          {!detailLoading && detailTab === 'expiry' && <div className="catalog-section-content"><h3>{ar ? 'تنبيهات الصلاحية خلال 21 يومًا' : 'Expiry alerts within 21 days'}</h3>{expiry.length ? <div className="catalog-table-wrapper"><table className="catalog-table"><thead><tr><th>{ar ? 'المخزن' : 'Warehouse'}</th><th>{ar ? 'الموقع' : 'Location'}</th><th>{ar ? 'التشغيلة' : 'Batch'}</th><th>{ar ? 'تاريخ الصلاحية' : 'Expiry date'}</th><th>{ar ? 'الأيام المتبقية' : 'Days left'}</th><th>{ar ? 'المتاح' : 'Available'}</th></tr></thead><tbody>{expiry.map((x, i) => <tr key={`${x.batchId}-${x.warehouseId}-${i}`}><td>{x.warehouseName}</td><td>{x.locationName}</td><td>{x.batchNumber}</td><td>{dt(x.expiryDate, ar)}</td><td>{x.daysUntilExpiry}</td><td>{num(x.quantityAvailable)} {x.unitName}</td></tr>)}</tbody></table></div> : <div className="catalog-empty">{ar ? 'لا توجد تشغيلات لهذا المنتج تنتهي خلال 21 يومًا.' : 'No batches for this product expire within 21 days.'}</div>}</div>}
          {notice && <div className="catalog-notice" role="status">{notice}</div>}
          <div className="catalog-modal-footer"><button type="button" className="catalog-refresh" onClick={refreshSelected} disabled={detailLoading}><RefreshCw size={14}/>{ar ? 'تحديث التفاصيل' : 'Refresh details'}</button><button type="button" className="catalog-secondary" onClick={() => setSelected(null)}>{ar ? 'إغلاق' : 'Close'}</button></div>
        </section>
      </div>}

      {showProductForm && <div className="catalog-modal-backdrop" role="presentation" onClick={() => setShowProductForm(false)}><section className="catalog-editor-modal" role="dialog" aria-modal="true" onClick={e => e.stopPropagation()}>
        <div className="catalog-manager-header"><div><span className="catalog-eyebrow">{ar ? 'بيانات الكتالوج' : 'PRODUCT MASTER DATA'}</span><h2>{editingProduct ? (ar ? 'تعديل المنتج' : 'Edit product') : (ar ? 'إضافة منتج جديد' : 'Create product')}</h2></div><button type="button" className="catalog-icon-button" onClick={() => setShowProductForm(false)}><X size={18}/></button></div>
        <form className="catalog-product-form" onSubmit={saveProduct}>
          <label>{ar ? 'كود المنتج / SKU' : 'Product code / SKU'}<input required maxLength={100} value={form.productCode} onChange={e => setForm(f => ({ ...f, productCode: e.target.value }))}/></label>
          <label>{ar ? 'اسم المنتج' : 'Product name'}<input required maxLength={500} value={form.name} onChange={e => setForm(f => ({ ...f, name: e.target.value }))}/></label>
          <label>{ar ? 'العلامة التجارية (إلزامي)' : 'Brand (required)'}<span className="catalog-field-with-action"><select required value={form.brandId} onChange={e => setForm(f => ({ ...f, brandId: e.target.value }))}><option value="">{ar ? 'اختاري الماركة' : 'Select brand'}</option>{brands.filter(b => b.isActive).map(b => <option key={b.brandId} value={b.brandId}>{b.name}</option>)}</select><button type="button" className="catalog-mini-add" onClick={() => setLookupKind('brand')}><Plus size={13}/></button></span></label>
          {!editingProduct && <label>{ar ? 'الوحدة الأساسية (إلزامي)' : 'Base unit (required)'}<span className="catalog-field-with-action"><select required value={form.baseUnitId} onChange={e => setForm(f => ({ ...f, baseUnitId: e.target.value }))}><option value="">{ar ? 'اختاري الوحدة' : 'Select unit'}</option>{units.filter(u => u.isActive).map(u => <option key={u.unitId} value={u.unitId}>{u.name} ({u.code})</option>)}</select><button type="button" className="catalog-mini-add" onClick={() => setLookupKind('unit')}><Plus size={13}/></button></span></label>}
          {editingProduct && <label>{ar ? 'الوحدة الأساسية' : 'Base unit'}<input disabled value={selected?.product.baseUnitName || ''}/><small>{ar ? 'لا يتم تغيير الوحدة الأساسية بعد إنشاء المنتج؛ أضيفي وحدة أخرى بمعامل تحويل.' : 'The base unit is fixed after creation; add another unit with a conversion factor.'}</small></label>}
          <label>{ar ? 'الحد الأدنى للمخزون' : 'Minimum stock'}<input required type="number" min="0" step="0.001" value={form.minimumStock} onChange={e => setForm(f => ({ ...f, minimumStock: e.target.value }))}/></label>
          <label className="catalog-check-label"><input type="checkbox" checked={form.expiryRequired} onChange={e => setForm(f => ({ ...f, expiryRequired: e.target.checked }))}/>{ar ? 'المنتج يتطلب متابعة الصلاحية' : 'Expiry tracking required'}</label>
          {editingProduct && <label className="catalog-check-label"><input type="checkbox" checked={form.isActive} onChange={e => setForm(f => ({ ...f, isActive: e.target.checked }))}/>{ar ? 'المنتج نشط' : 'Product active'}</label>}
          <fieldset><legend>{ar ? 'التصنيفات (متعدد)' : 'Categories (multiple)'}</legend><div className="catalog-choice-grid">{categories.filter(c => c.isActive).map(c => <label key={c.categoryId}><input type="checkbox" checked={form.categoryIds.includes(c.categoryId)} onChange={e => setForm(f => ({ ...f, categoryIds: e.target.checked ? [...f.categoryIds, c.categoryId] : f.categoryIds.filter(id => id !== c.categoryId) }))}/><span>{c.name}</span></label>)}</div><button type="button" className="catalog-link" onClick={() => setLookupKind('category')}><Plus size={13}/>{ar ? 'إضافة تصنيف جديد' : 'Create category'}</button></fieldset>
          {!editingProduct && <><label>{ar ? 'باركود أساسي (اختياري)' : 'Primary barcode (optional)'}<input value={form.primaryBarcode} onChange={e => setForm(f => ({ ...f, primaryBarcode: e.target.value }))}/></label><label>{ar ? 'نوع الباركود' : 'Barcode type'}<select value={form.primaryBarcodeType} onChange={e => setForm(f => ({ ...f, primaryBarcodeType: e.target.value }))}><option>OTHER</option><option>EAN13</option><option>EAN8</option><option>UPC</option><option>INTERNAL</option></select></label></>}
          <div className="catalog-editor-actions"><button type="submit" className="catalog-primary" disabled={busy || lookupsLoading}>{busy ? (ar ? 'جارٍ الحفظ...' : 'Saving...') : (editingProduct ? (ar ? 'حفظ التعديلات' : 'Save changes') : (ar ? 'إنشاء المنتج' : 'Create product'))}</button><button type="button" className="catalog-secondary" onClick={() => setShowProductForm(false)}>{ar ? 'إلغاء' : 'Cancel'}</button></div>
        </form>
      </section></div>}

      {lookupKind && <div className="catalog-modal-backdrop lookup-backdrop" role="presentation" onClick={() => setLookupKind(null)}><section className="catalog-editor-modal lookup-modal" role="dialog" aria-modal="true" onClick={e => e.stopPropagation()}><div className="catalog-manager-header"><h2>{ar ? 'إضافة قيمة جديدة' : 'Create lookup value'}</h2><button type="button" className="catalog-icon-button" onClick={() => setLookupKind(null)}><X size={18}/></button></div><form className="catalog-product-form" onSubmit={saveLookup}><label>{ar ? 'الكود' : 'Code'}<input required maxLength={50} value={lookupCode} onChange={e => setLookupCode(e.target.value)}/></label><label>{ar ? 'الاسم' : 'Name'}<input required maxLength={250} value={lookupName} onChange={e => setLookupName(e.target.value)}/></label><div className="catalog-editor-actions"><button className="catalog-primary" disabled={busy}>{ar ? 'إضافة' : 'Create'}</button><button type="button" className="catalog-secondary" onClick={() => setLookupKind(null)}>{ar ? 'إلغاء' : 'Cancel'}</button></div></form></section></div>}
    </section>
  );
}
