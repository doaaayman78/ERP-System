export interface Warehouse {
  warehouseId: number;
  code: string;
  name: string;
  address: string | null;
  managerUserId: number | null;
  isActive: boolean;
  createdAt: string;
}

export interface CatalogProduct {
  productId: number;
  productCode: string;
  name: string;
  barcode: string | null;
  categoryIds: number[];
  categoryNames: string[];
  brandId: number | null;
  brandName: string | null;
  baseUnitId: number | null;
  baseUnitName: string | null;
  minimumStock: number;
  expiryRequired: boolean;
  isActive: boolean;
  createdAt: string;
  unitsCount: number;
  barcodesCount: number;
  suppliersCount: number;
}

export interface CatalogCategory {
  categoryId: number;
  code: string;
  name: string;
  isActive: boolean;
  productCount: number;
}

export interface CatalogBrand {
  brandId: number;
  code: string;
  name: string;
  isActive: boolean;
  productCount: number;
}

export interface ProductFilters {
  search?: string;
  categoryId?: number;
  brandId?: number;
  includeInactive?: boolean;
  limit?: number;
  offset?: number;
}

export interface StockBalance {
  stockBalanceId: number;
  productId: number;
  productCode: string;
  productName: string;
  unitId: number;
  unitCode: string;
  unitName: string;
  warehouseId: number;
  warehouseCode: string;
  warehouseName: string;
  locationId: number;
  locationCode: string;
  locationName: string;
  batchId: number | null;
  batchNumber: string | null;
  expiryDate: string | null;
  quantityOnHand: number;
  quantityReserved: number;
  quantityAvailable: number;
  isExpired: boolean;
}

export interface BatchStock {
  batchId: number | null;
  batchNumber: string | null;
  productId: number;
  productCode: string;
  productName: string;
  unitId: number;
  unitCode: string;
  unitName: string;
  warehouseId: number;
  warehouseName: string;
  locationId: number;
  locationName: string;
  expiryDate: string | null;
  daysUntilExpiry: number | null;
  expiryStatus: string;
  quantityOnHand: number;
  quantityReserved: number;
  quantityAvailable: number;
}

export interface StorageLocation {
  locationId: number;
  warehouseId: number;
  code: string;
  name: string;
  isActive: boolean;
}

export interface WarehouseReceipt {
  receiptId: number;
  receiptNumber: string;
  purchaseInvoiceId: number | null;
  supplierId: number;
  warehouseId: number;
  locationId: number;
  receivedBy: number;
  confirmedBy: number | null;
  receivedAt: string;
  status: string;
  createdAt: string;
  updatedAt: string;
}

export interface WarehouseReceiptLine {
  receiptLineId: number;
  receiptId: number;
  productId: number;
  productCode: string;
  productName: string;
  unitId: number;
  unitName: string;
  quantity: number;
  bonusQuantity: number;
  purchaseInvoiceLineId: number | null;
  purchasePrice: number;
  discount: number;
  batchId: number | null;
  expiryDate: string | null;
  supplierLotNumber: string | null;
  manufactureDate: string | null;
}

export interface CreateWarehouseReceiptRequest {
  purchaseInvoiceId?: number | null;
  supplierId: number;
  warehouseId: number;
  locationId: number;
  receivedBy: number;
}

export interface AddWarehouseReceiptLineRequest {
  productId: number;
  unitId: number;
  quantity: number;
  bonusQuantity: number;
  purchaseInvoiceLineId?: number | null;
  purchasePrice?: number | null;
  discount: number;
  expiryDate?: string | null;
  supplierLotNumber?: string | null;
  manufactureDate?: string | null;
}

export interface SalesOrderLine {
  salesOrderLineId: number;
  productId: number;
  productCode: string;
  productName: string;
  unitId: number;
  unitCode: string;
  requestedQuantity: number;
  reservedQuantity: number;
  fulfilledQuantity: number;
  backorderedQuantity: number;
  unitPrice: number;
  discount: number;
  lineTotal: number;
}

export interface SalesOrder {
  salesOrderId: number;
  orderNumber: string;
  customerId: number;
  customerName: string;
  warehouseId: number;
  warehouseName: string;
  orderDate: string;
  saleType: 'RETAIL' | 'WHOLESALE' | string;
  status: string;
  subtotal: number;
  discount: number;
  total: number;
  createdBy: number;
  createdAt: string;
  lines: SalesOrderLine[];
}

export interface BackorderAllocationResult {
  ordersUpdated: number;
  linesAllocated: number;
  reservationLinesCreated: number;
}

const API_BASE_URL = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/+$/, '');
export interface EntityRow { entity_id:number; entity_code:string; name:string; phone:string; email:string|null; address:string|null; tax_number:string|null; commercial_registration_number:string|null; entity_type:string; status:string; roles:string; customer_type:string|null; customer_credit:number|null; supplier_credit:number|null; customer_terms:number|null; supplier_terms:number|null; customer_balance:number; supplier_balance:number; created_at:string; last_activity_at:string|null }
export function getEntities(search=''): Promise<EntityRow[]> { return request(`/api/v1/entities${search ? `?search=${encodeURIComponent(search)}` : ''}`); }
export interface EntityActivity { audit_id:number; user_id:number|null; actor:string; action:string; entity_type:string; entity_id:string; reason:string|null; new_values:unknown; occurred_at:string }
export function getEntityActivity(): Promise<EntityActivity[]> { return request('/api/v1/entities/activity'); }
export function setEntityStatus(id:number,status:'ACTIVE'|'INACTIVE'): Promise<unknown> { return request(`/api/v1/entities/${id}/status`,{method:'PATCH',body:JSON.stringify({status})}); }
export function deleteEntity(id:number): Promise<void> { return request(`/api/v1/entities/${id}`,{method:'DELETE'}); }
export function createEntity(payload: {name:string;phone:string;roles:string[];entityType:string;email?:string;address?:string;taxNumber?:string;commercialRegistrationNumber?:string;customerType?:string;creditLimit?:number;paymentTermsDays?:number;openingBalance?:number}): Promise<{entityId:number;entityCode:string}> { return request('/api/v1/entities',{method:'POST',body:JSON.stringify(payload)}); }
export function updateEntity(id:number,payload: {name:string;phone:string;roles:string[];entityType:string;email?:string;address?:string;taxNumber?:string;commercialRegistrationNumber?:string;customerType?:string;creditLimit?:number;paymentTermsDays?:number}): Promise<{entityId:number}> { return request(`/api/v1/entities/${id}`,{method:'PUT',body:JSON.stringify(payload)}); }

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set('Accept', 'application/json');
  if (init.body) headers.set('Content-Type', 'application/json');

  const response = await fetch(`${API_BASE_URL}${path}`, {
    ...init,
    headers,
  });

  const raw = await response.text();
  let data: unknown = null;
  if (raw) {
    try {
      data = JSON.parse(raw);
    } catch {
      throw new Error('The API returned an invalid response.');
    }
  }

  if (!response.ok) {
    const message = data && typeof data === 'object' && 'message' in data && typeof data.message === 'string'
      ? data.message
      : `API request failed (${response.status})`;
    throw new Error(message);
  }

  return data as T;
}

function queryString(values: Record<string, string | number | boolean | undefined | null>): string {
  const params = new URLSearchParams();
  Object.entries(values).forEach(([key, value]) => {
    if (value !== undefined && value !== null && value !== '') params.set(key, String(value));
  });
  const value = params.toString();
  return value ? `?${value}` : '';
}

export function getWarehouses(): Promise<Warehouse[]> {
  return request('/api/v1/inventory/warehouses?includeInactive=true');
}

export function getProducts(filters: ProductFilters = {}): Promise<CatalogProduct[]> {
  return request(`/api/v1/catalog/products${queryString({
    search: filters.search?.trim(), categoryId: filters.categoryId, brandId: filters.brandId,
    includeInactive: filters.includeInactive ?? false, limit: filters.limit ?? 100, offset: filters.offset ?? 0,
  })}`);
}

export function getCategories(): Promise<CatalogCategory[]> {
  return request('/api/v1/catalog/categories');
}

export function getBrands(): Promise<CatalogBrand[]> {
  return request('/api/v1/catalog/brands');
}

export function getStockBalances(warehouseId: number): Promise<StockBalance[]> {
  return request(`/api/v1/inventory/stock${queryString({ warehouseId, limit: 200, offset: 0 })}`);
}

export function getBatchStock(warehouseId: number, expiryStatus = 'all'): Promise<BatchStock[]> {
  return request(`/api/v1/inventory/batches${queryString({ warehouseId, expiryStatus, expiryWithinDays: 21, limit: 200, offset: 0 })}`);
}

export function getWarehouseLocations(warehouseId: number): Promise<StorageLocation[]> {
  return request(`/api/v1/inventory/warehouses/${warehouseId}/locations`);
}

export function getWarehouseReceipts(warehouseId: number): Promise<WarehouseReceipt[]> {
  return request(`/api/v1/inventory/receipts${queryString({ warehouseId, limit: 100, offset: 0 })}`);
}

export function getWarehouseReceipt(receiptId: number): Promise<WarehouseReceipt> {
  return request(`/api/v1/inventory/receipts/${receiptId}`);
}

export function getWarehouseReceiptLines(receiptId: number): Promise<WarehouseReceiptLine[]> {
  return request(`/api/v1/inventory/receipts/${receiptId}/lines`);
}

export function createWarehouseReceipt(payload: CreateWarehouseReceiptRequest): Promise<WarehouseReceipt> {
  return request('/api/v1/inventory/receipts', { method: 'POST', body: JSON.stringify(payload) });
}

export function addWarehouseReceiptLine(receiptId: number, payload: AddWarehouseReceiptLineRequest): Promise<WarehouseReceiptLine> {
  return request(`/api/v1/inventory/receipts/${receiptId}/lines`, { method: 'POST', body: JSON.stringify(payload) });
}

export function updateWarehouseReceiptLine(receiptId: number, lineId: number, payload: AddWarehouseReceiptLineRequest): Promise<WarehouseReceiptLine> {
  return request(`/api/v1/inventory/receipts/${receiptId}/lines/${lineId}`, { method: 'PUT', body: JSON.stringify(payload) });
}

export function deleteWarehouseReceiptLine(receiptId: number, lineId: number): Promise<void> {
  return request(`/api/v1/inventory/receipts/${receiptId}/lines/${lineId}`, { method: 'DELETE' });
}

export function confirmWarehouseReceipt(receiptId: number, confirmedBy: number): Promise<unknown> {
  return request(`/api/v1/inventory/receipts/${receiptId}/confirm`, { method: 'POST', body: JSON.stringify({ confirmedBy }) });
}

export function getSalesOrder(salesOrderId: number): Promise<SalesOrder> {
  return request(`/api/v1/sales/orders/${salesOrderId}`);
}

export function createSalesOrder(payload: { customerId: number; warehouseId: number; saleType: string; createdBy: number }): Promise<SalesOrder> {
  return request('/api/v1/sales/orders', { method: 'POST', body: JSON.stringify(payload) });
}

export function addSalesOrderLine(salesOrderId: number, payload: { productId: number; unitId: number; quantity: number }): Promise<SalesOrderLine> {
  return request(`/api/v1/sales/orders/${salesOrderId}/lines`, { method: 'POST', body: JSON.stringify(payload) });
}

export function confirmSalesOrder(salesOrderId: number, confirmedBy: number): Promise<SalesOrder> {
  return request(`/api/v1/sales/orders/${salesOrderId}/confirm`, { method: 'POST', body: JSON.stringify({ confirmedBy }) });
}

export function fulfillSalesOrder(salesOrderId: number, fulfilledBy: number, lines: { salesOrderLineId: number; quantity: number }[]): Promise<SalesOrder> {
  return request(`/api/v1/sales/orders/${salesOrderId}/fulfill`, { method: 'POST', body: JSON.stringify({ fulfilledBy, lines }) });
}

export function cancelSalesOrder(salesOrderId: number, cancelledBy: number, reason: string): Promise<SalesOrder> {
  return request(`/api/v1/sales/orders/${salesOrderId}/cancel`, { method: 'POST', body: JSON.stringify({ cancelledBy }) });
}

export function allocateBackorders(payload: { warehouseId: number; allocatedBy: number; productId?: number }): Promise<BackorderAllocationResult> {
  return request('/api/v1/sales/backorders/allocate', { method: 'POST', body: JSON.stringify(payload) });
}

// Catalog management and inventory insight APIs (added 2026-12-14)
export interface CatalogUnit {
  unitId: number;
  code: string;
  name: string;
  isActive: boolean;
}

export interface ProductUnit {
  productUnitId: number;
  productId: number;
  unitId: number;
  unitCode: string;
  unitName: string;
  conversionFactor: number;
  isBaseUnit: boolean;
  isDefaultPurchaseUnit: boolean;
  isDefaultSalesUnit: boolean;
}

export interface ProductBarcode {
  productBarcodeId: number;
  productId: number;
  productUnitId: number | null;
  barcode: string;
  barcodeType: string;
  isPrimary: boolean;
  isActive: boolean;
  source: string;
}

export interface ProductSupplier {
  supplierProductId: number;
  supplierId: number;
  supplierName: string;
  productId: number;
  supplierProductCode: string | null;
  supplierProductName: string | null;
  lastPurchasePrice: number | null;
  leadTimeDays: number | null;
  isPreferred: boolean;
  isActive: boolean;
}

export interface ProductDetail {
  product: CatalogProduct;
  units: ProductUnit[];
  barcodes: ProductBarcode[];
  categories: CatalogCategory[];
  suppliers: ProductSupplier[];
}

export interface CreateProductPayload {
  productCode: string;
  name: string;
  brandId: number;
  baseUnitId: number;
  minimumStock: number;
  expiryRequired: boolean;
  categoryIds: number[];
  primaryCategoryId: number | null;
  primaryBarcode?: string | null;
  primaryBarcodeType?: string;
}

export interface UpdateProductPayload {
  productCode: string;
  name: string;
  brandId: number;
  minimumStock: number;
  expiryRequired: boolean;
  isActive: boolean;
}

export interface UpsertProductUnitPayload {
  unitId: number;
  conversionFactor: number;
  isDefaultPurchaseUnit: boolean;
  isDefaultSalesUnit: boolean;
}

export interface UpsertProductBarcodePayload {
  productUnitId: number | null;
  barcode: string;
  barcodeType: string;
  isPrimary: boolean;
}

export interface UpsertProductSupplierPayload {
  supplierId: number;
  supplierProductCode: string | null;
  supplierProductName: string | null;
  lastPurchasePrice: number | null;
  leadTimeDays: number | null;
  isPreferred: boolean;
  isActive: boolean;
}

export interface InventoryStockMovement {
  movementId: number;
  productId: number;
  productCode: string;
  productName: string;
  unitId: number;
  unitCode: string;
  unitName: string;
  warehouseId: number;
  warehouseCode: string;
  warehouseName: string;
  locationId: number;
  locationCode: string;
  locationName: string;
  batchId: number | null;
  batchNumber: string | null;
  expiryDate: string | null;
  movementType: string;
  quantityDelta: number;
  referenceType: string | null;
  referenceId: string | null;
  occurredAt: string;
  performedBy: number | null;
  metadata: string;
}

export interface InventoryMwa {
  productId: number;
  productCode: string;
  productName: string;
  warehouseId: number;
  warehouseCode: string;
  warehouseName: string;
  baseUnitId: number;
  baseUnitCode: string;
  baseUnitName: string;
  quantityOnHand: number;
  averageUnitCost: number;
  inventoryValue: number;
  updatedAt: string;
}

export interface InventoryMwaLedgerEntry {
  mwaCostEntryId: number;
  productId: number;
  productCode: string;
  productName: string;
  warehouseId: number;
  warehouseName: string;
  baseUnitId: number;
  baseUnitName: string;
  movementId: number | null;
  referenceType: string;
  referenceId: string;
  entryType: string;
  quantityBefore: number;
  quantityDelta: number;
  quantityAfter: number;
  unitCost: number;
  valueBefore: number;
  valueDelta: number;
  valueAfter: number;
  averageUnitCostAfter: number;
  createdBy: number | null;
  createdAt: string;
}

export interface InventoryExpiryAlert {
  productId: number;
  productCode: string;
  productName: string;
  unitId: number;
  unitCode: string;
  unitName: string;
  warehouseId: number;
  warehouseCode: string;
  warehouseName: string;
  locationId: number;
  locationCode: string;
  locationName: string;
  batchId: number;
  batchNumber: string;
  expiryDate: string;
  daysUntilExpiry: number;
  quantityAvailable: number;
}

export interface WarehouseInventoryValue {
  warehouseId: number;
  warehouseCode: string;
  warehouseName: string;
  totalInventoryValue: number;
  lastValuationUpdate: string | null;
}

export function getCatalogUnits(includeInactive = false): Promise<CatalogUnit[]> {
  return request(`/api/v1/catalog/units${queryString({ includeInactive })}`);
}

export function getProductDetail(productId: number): Promise<ProductDetail> {
  return request(`/api/v1/catalog/products/${productId}`);
}

export function createCatalogProduct(payload: CreateProductPayload): Promise<{ productId: number }> {
  return request('/api/v1/catalog/products', { method: 'POST', body: JSON.stringify(payload) });
}

export function updateCatalogProduct(productId: number, payload: UpdateProductPayload): Promise<void> {
  return request(`/api/v1/catalog/products/${productId}`, { method: 'PUT', body: JSON.stringify(payload) });
}

export function setProductCategories(productId: number, categoryIds: number[], primaryCategoryId: number | null): Promise<void> {
  return request(`/api/v1/catalog/products/${productId}/categories`, {
    method: 'PUT', body: JSON.stringify({ categoryIds, primaryCategoryId }),
  });
}

export function addProductUnit(productId: number, payload: UpsertProductUnitPayload): Promise<{ productUnitId: number }> {
  return request(`/api/v1/catalog/products/${productId}/units`, { method: 'POST', body: JSON.stringify(payload) });
}

export function updateProductUnit(productId: number, productUnitId: number, payload: UpsertProductUnitPayload): Promise<void> {
  return request(`/api/v1/catalog/products/${productId}/units/${productUnitId}`, { method: 'PUT', body: JSON.stringify(payload) });
}

export function deactivateProductUnit(productId: number, productUnitId: number): Promise<void> {
  return request(`/api/v1/catalog/products/${productId}/units/${productUnitId}`, { method: 'DELETE' });
}

export function addProductBarcode(productId: number, payload: UpsertProductBarcodePayload): Promise<{ productBarcodeId: number }> {
  return request(`/api/v1/catalog/products/${productId}/barcodes`, { method: 'POST', body: JSON.stringify(payload) });
}

export function updateProductBarcode(productId: number, barcodeId: number, payload: UpsertProductBarcodePayload): Promise<void> {
  return request(`/api/v1/catalog/products/${productId}/barcodes/${barcodeId}`, { method: 'PUT', body: JSON.stringify(payload) });
}

export function deactivateProductBarcode(productId: number, barcodeId: number): Promise<void> {
  return request(`/api/v1/catalog/products/${productId}/barcodes/${barcodeId}`, { method: 'DELETE' });
}

export function upsertProductSupplier(productId: number, payload: UpsertProductSupplierPayload): Promise<{ supplierProductId: number }> {
  return request(`/api/v1/catalog/products/${productId}/suppliers`, { method: 'POST', body: JSON.stringify(payload) });
}

export function deactivateProductSupplier(productId: number, supplierProductId: number): Promise<void> {
  return request(`/api/v1/catalog/products/${productId}/suppliers/${supplierProductId}`, { method: 'DELETE' });
}

export function createCatalogBrand(payload: { code: string; name: string; isActive: boolean }): Promise<{ brandId: number }> {
  return request('/api/v1/catalog/brands', { method: 'POST', body: JSON.stringify(payload) });
}

export function createCatalogCategory(payload: { code: string; name: string; isActive: boolean }): Promise<{ categoryId: number }> {
  return request('/api/v1/catalog/categories', { method: 'POST', body: JSON.stringify(payload) });
}

export function createCatalogUnit(payload: { code: string; name: string; isActive: boolean }): Promise<{ unitId: number }> {
  return request('/api/v1/catalog/units', { method: 'POST', body: JSON.stringify(payload) });
}

export function getInventoryMovements(filters: { warehouseId?: number; productId?: number; limit?: number; offset?: number } = {}): Promise<InventoryStockMovement[]> {
  return request(`/api/v1/inventory/movements${queryString(filters)}`);
}

export function getInventoryMwa(filters: { warehouseId?: number; productId?: number; limit?: number; offset?: number } = {}): Promise<InventoryMwa[]> {
  return request(`/api/v1/inventory/mwa${queryString(filters)}`);
}

export function getInventoryMwaLedger(filters: { warehouseId?: number; productId?: number; limit?: number; offset?: number } = {}): Promise<InventoryMwaLedgerEntry[]> {
  return request(`/api/v1/inventory/mwa/ledger${queryString(filters)}`);
}

export function getInventoryExpiryAlerts(filters: { warehouseId?: number; productId?: number; withinDays?: number; limit?: number; offset?: number } = {}): Promise<InventoryExpiryAlert[]> {
  return request(`/api/v1/inventory/expiry-alerts${queryString({ withinDays: 21, limit: 50, offset: 0, ...filters })}`);
}

export function getWarehouseInventoryValues(): Promise<WarehouseInventoryValue[]> {
  return request('/api/v1/inventory/mwa/total-value');
}

// Suppliers API (party.business_entities / party.supplier_profiles) (added 2026-12-19)
export interface SupplierListItem {
  supplierId: number;
  entityCode: string;
  name: string;
  displayName: string | null;
  phone: string | null;
  email: string | null;
  status: 'ACTIVE' | 'INACTIVE' | 'BLOCKED' | string;
  creditLimit: number;
  paymentTermsDays: number;
  balance: number;
  createdAt: string;
}

export interface SupplierDetail {
  supplierId: number;
  entityCode: string;
  entityType: 'PERSON' | 'ORGANIZATION' | string;
  legalName: string;
  displayName: string | null;
  name: string;
  phone: string | null;
  email: string | null;
  address: string | null;
  taxNumber: string | null;
  commercialRegistrationNumber: string | null;
  notes: string | null;
  status: 'ACTIVE' | 'INACTIVE' | 'BLOCKED' | string;
  creditLimit: number;
  paymentTermsDays: number;
  balance: number;
  createdAt: string;
  updatedAt: string;
  isAlsoCustomer: boolean;
}

export interface SupplierTransaction {
  statementDate: string;
  reference: string;
  entryType: string;
  amount: number;
}

export interface SupplierFilters {
  search?: string;
  status?: string;
  includeInactive?: boolean;
  limit?: number;
  offset?: number;
}

export interface CreateSupplierPayload {
  entityCode?: string | null;
  entityType: 'PERSON' | 'ORGANIZATION';
  legalName: string;
  displayName?: string | null;
  phone?: string | null;
  email?: string | null;
  address?: string | null;
  taxNumber?: string | null;
  commercialRegistrationNumber?: string | null;
  notes?: string | null;
  creditLimit: number;
  paymentTermsDays: number;
  alsoCustomer: boolean;
}

export interface UpdateSupplierPayload {
  legalName: string;
  displayName?: string | null;
  phone?: string | null;
  email?: string | null;
  address?: string | null;
  taxNumber?: string | null;
  commercialRegistrationNumber?: string | null;
  notes?: string | null;
  status: 'ACTIVE' | 'INACTIVE' | 'BLOCKED';
}

export function getSuppliers(filters: SupplierFilters = {}): Promise<SupplierListItem[]> {
  return request(`/api/v1/suppliers${queryString({
    search: filters.search?.trim(), status: filters.status,
    includeInactive: filters.includeInactive ?? false, limit: filters.limit ?? 100, offset: filters.offset ?? 0,
  })}`);
}

export function getSupplier(supplierId: number): Promise<SupplierDetail> {
  return request(`/api/v1/suppliers/${supplierId}`);
}

export function createSupplier(payload: CreateSupplierPayload): Promise<{ supplierId: number }> {
  return request('/api/v1/suppliers', { method: 'POST', body: JSON.stringify(payload) });
}

export function updateSupplier(supplierId: number, payload: UpdateSupplierPayload): Promise<void> {
  return request(`/api/v1/suppliers/${supplierId}`, { method: 'PUT', body: JSON.stringify(payload) });
}

export function setSupplierCreditLimit(supplierId: number, creditLimit: number): Promise<void> {
  return request(`/api/v1/suppliers/${supplierId}/credit-limit`, { method: 'PUT', body: JSON.stringify({ creditLimit }) });
}

export function setSupplierPaymentTerms(supplierId: number, paymentTermsDays: number): Promise<void> {
  return request(`/api/v1/suppliers/${supplierId}/payment-terms`, { method: 'PUT', body: JSON.stringify({ paymentTermsDays }) });
}

export function getSupplierBalance(supplierId: number): Promise<{ supplierId: number; balance: number }> {
  return request(`/api/v1/suppliers/${supplierId}/balance`);
}

export function getSupplierTransactions(supplierId: number): Promise<SupplierTransaction[]> {
  return request(`/api/v1/suppliers/${supplierId}/transactions`);
}
