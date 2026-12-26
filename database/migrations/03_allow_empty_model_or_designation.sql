-- PKI.Inventory: разрешить отсутствие модели ИЛИ обозначения.
-- Безопасно выполнять на существующей БД pki_inventory (схема public).
-- NOT NULL, связи, таблицы и индексы не изменяются.
-- Приложение обеспечивает правило: хотя бы одно из полей Model или Designation заполнено.

BEGIN;

ALTER TABLE public.product_models
    DROP CONSTRAINT IF EXISTS ck_product_models_name_not_empty;

ALTER TABLE public.items
    DROP CONSTRAINT IF EXISTS ck_items_designation_not_empty;

COMMIT;
