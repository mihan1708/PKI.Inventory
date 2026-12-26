-- PKI.Inventory 0.1.14
-- Сохраняет состояние режима связи для каждой плановой позиции.
ALTER TABLE public.composition_positions
    ADD COLUMN IF NOT EXISTS link_mode BOOLEAN NOT NULL DEFAULT TRUE;
