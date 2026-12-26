-- PKI.Inventory — PostgreSQL 18
-- Выполнять ПОСЛЕ 01_create_database.sql, подключившись к pki_inventory.
-- Создаёт объекты только в public. Не содержит DROP/ALTER существующих объектов.

BEGIN;

CREATE TABLE public.projects (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name            text NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    status          text NOT NULL DEFAULT 'В работе',
    contract_number text,
    CONSTRAINT ck_projects_name_not_empty CHECK (length(btrim(name)) > 0)
);
CREATE UNIQUE INDEX ux_projects_name_ci ON public.projects (lower(btrim(name)));

CREATE TABLE public.pki_types (
    id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name        text NOT NULL,
    level       integer NOT NULL,
    CONSTRAINT ck_pki_types_name_not_empty CHECK (length(btrim(name)) > 0),
    CONSTRAINT ck_pki_types_level_positive CHECK (level > 0)
);
CREATE UNIQUE INDEX ux_pki_types_name_ci ON public.pki_types (lower(btrim(name)));
CREATE INDEX ix_pki_types_level ON public.pki_types (level);

CREATE TABLE public.manufacturers (
    id   uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL,
    CONSTRAINT ck_manufacturers_name_not_empty CHECK (length(btrim(name)) > 0)
);
CREATE UNIQUE INDEX ux_manufacturers_name_ci ON public.manufacturers (lower(btrim(name)));

CREATE TABLE public.countries (
    id   uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL,
    CONSTRAINT ck_countries_name_not_empty CHECK (length(btrim(name)) > 0)
);
CREATE UNIQUE INDEX ux_countries_name_ci ON public.countries (lower(btrim(name)));

CREATE TABLE public.product_models (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    pki_type_id     uuid NOT NULL REFERENCES public.pki_types(id) ON DELETE RESTRICT,
    name            text NOT NULL,
    manufacturer_id uuid REFERENCES public.manufacturers(id) ON DELETE RESTRICT,
    country_id      uuid REFERENCES public.countries(id) ON DELETE RESTRICT
);
CREATE UNIQUE INDEX ux_product_models_identity_ci
    ON public.product_models (
        pki_type_id,
        lower(btrim(name)),
        COALESCE(manufacturer_id, '00000000-0000-0000-0000-000000000000'::uuid),
        COALESCE(country_id, '00000000-0000-0000-0000-000000000000'::uuid)
    );
CREATE INDEX ix_product_models_type ON public.product_models(pki_type_id);

CREATE TABLE public.items (
    id               uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    project_id       uuid NOT NULL REFERENCES public.projects(id) ON DELETE CASCADE,
    product_model_id uuid NOT NULL REFERENCES public.product_models(id) ON DELETE RESTRICT,
    designation      text NOT NULL,
    serial_number    text NOT NULL,
    note             text,
    CONSTRAINT ck_items_serial_not_empty CHECK (length(btrim(serial_number)) > 0)
);
-- Серийный номер уникален в пределах ProductModel + Designation, без учёта регистра.
-- Проект в ключ уникальности не входит.
CREATE UNIQUE INDEX ux_items_model_designation_serial_ci
    ON public.items(product_model_id, lower(btrim(designation)), lower(btrim(serial_number)));
CREATE INDEX ix_items_project ON public.items(project_id);
CREATE INDEX ix_items_model ON public.items(product_model_id);
CREATE INDEX ix_items_serial_ci ON public.items(lower(btrim(serial_number)));

CREATE TABLE public.composition_positions (
    id                  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    parent_item_id      uuid NOT NULL REFERENCES public.items(id) ON DELETE CASCADE,
    child_item_id       uuid REFERENCES public.items(id) ON DELETE SET NULL,
    designation_snapshot text,
    type_snapshot       text,
    model_snapshot      text,
    manufacturer_snapshot text,
    country_snapshot    text,
    serial_snapshot     text,
    quantity            integer NOT NULL DEFAULT 1,
    note                text,
    position_order      integer NOT NULL,
    link_mode           boolean NOT NULL DEFAULT TRUE,
    CONSTRAINT ck_composition_quantity CHECK (quantity >= 1),
    CONSTRAINT ck_composition_order CHECK (position_order >= 0),
    CONSTRAINT ck_composition_not_self CHECK (child_item_id IS NULL OR child_item_id <> parent_item_id)
);
-- Физический Item может быть включён максимум в одну позицию состава во всей системе.
CREATE UNIQUE INDEX ux_composition_child_item ON public.composition_positions(child_item_id)
    WHERE child_item_id IS NOT NULL;
CREATE INDEX ix_composition_parent_order ON public.composition_positions(parent_item_id, position_order, id);

CREATE TABLE public.finished_products (
    id      uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id uuid NOT NULL UNIQUE REFERENCES public.items(id) ON DELETE CASCADE
);

CREATE TABLE public.app_users (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    username      text NOT NULL,
    password_hash text NOT NULL,
    role          text NOT NULL DEFAULT 'User',
    is_blocked    boolean NOT NULL DEFAULT false,
    last_login_at timestamptz,
    created_at    timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_app_users_role CHECK (role IN ('Admin', 'User')),
    CONSTRAINT ck_app_users_username_not_empty CHECK (length(btrim(username)) > 0),
    CONSTRAINT ck_app_users_password_hash_not_empty CHECK (length(password_hash) > 0)
);
CREATE UNIQUE INDEX ux_app_users_username_ci ON public.app_users(lower(btrim(username)));

CREATE TABLE public.user_sessions (
    id           uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id      uuid NOT NULL REFERENCES public.app_users(id) ON DELETE CASCADE,
    created_at   timestamptz NOT NULL DEFAULT now(),
    last_seen_at timestamptz NOT NULL DEFAULT now(),
    expires_at   timestamptz NOT NULL,
    ended_at     timestamptz,
    remote_ip    inet,
    user_agent   text,
    CONSTRAINT ck_user_sessions_expiry CHECK (expires_at > created_at)
);
CREATE INDEX ix_user_sessions_user_active ON public.user_sessions(user_id, expires_at) WHERE ended_at IS NULL;

CREATE TABLE public.audit_log (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    project_id  uuid REFERENCES public.projects(id) ON DELETE CASCADE,
    user_id     uuid REFERENCES public.app_users(id) ON DELETE SET NULL,
    action      text NOT NULL,
    entity_type text NOT NULL,
    entity_id   text,
    details     jsonb,
    created_at  timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_audit_action_not_empty CHECK (length(btrim(action)) > 0),
    CONSTRAINT ck_audit_entity_type_not_empty CHECK (length(btrim(entity_type)) > 0)
);
CREATE INDEX ix_audit_project_created ON public.audit_log(project_id, created_at DESC);
CREATE INDEX ix_audit_created ON public.audit_log(created_at DESC);

-- Нормализация строковых значений справочников и атрибутов при записи.
CREATE OR REPLACE FUNCTION public.fn_trim_catalog_values()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_TABLE_NAME IN ('pki_types','manufacturers','countries') THEN
        NEW.name := btrim(NEW.name);
    ELSIF TG_TABLE_NAME = 'product_models' THEN
        NEW.name := btrim(NEW.name);
    ELSIF TG_TABLE_NAME = 'items' THEN
        NEW.designation := btrim(NEW.designation);
        NEW.serial_number := btrim(NEW.serial_number);
    ELSIF TG_TABLE_NAME = 'projects' THEN
        NEW.name := btrim(NEW.name);
        IF NEW.contract_number IS NOT NULL THEN NEW.contract_number := btrim(NEW.contract_number); END IF;
    ELSIF TG_TABLE_NAME = 'app_users' THEN
        NEW.username := btrim(NEW.username);
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER tr_projects_trim BEFORE INSERT OR UPDATE OF name, contract_number ON public.projects
FOR EACH ROW EXECUTE FUNCTION public.fn_trim_catalog_values();
CREATE TRIGGER tr_pki_types_trim BEFORE INSERT OR UPDATE OF name ON public.pki_types
FOR EACH ROW EXECUTE FUNCTION public.fn_trim_catalog_values();
CREATE TRIGGER tr_manufacturers_trim BEFORE INSERT OR UPDATE OF name ON public.manufacturers
FOR EACH ROW EXECUTE FUNCTION public.fn_trim_catalog_values();
CREATE TRIGGER tr_countries_trim BEFORE INSERT OR UPDATE OF name ON public.countries
FOR EACH ROW EXECUTE FUNCTION public.fn_trim_catalog_values();
CREATE TRIGGER tr_product_models_trim BEFORE INSERT OR UPDATE OF name ON public.product_models
FOR EACH ROW EXECUTE FUNCTION public.fn_trim_catalog_values();
CREATE TRIGGER tr_items_trim BEFORE INSERT OR UPDATE OF designation, serial_number ON public.items
FOR EACH ROW EXECUTE FUNCTION public.fn_trim_catalog_values();
CREATE TRIGGER tr_app_users_trim BEFORE INSERT OR UPDATE OF username ON public.app_users
FOR EACH ROW EXECUTE FUNCTION public.fn_trim_catalog_values();

-- Проверки состава: один проект, уровень компонента строго ниже, нет циклов.
CREATE OR REPLACE FUNCTION public.fn_validate_composition_position()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    v_parent_project uuid;
    v_child_project uuid;
    v_parent_level integer;
    v_child_level integer;
    v_cycle boolean;
BEGIN
    -- Сериализуем изменения графа состава, чтобы параллельные транзакции
    -- не могли одновременно создать взаимный цикл.
    PERFORM pg_advisory_xact_lock(784512309);

    SELECT i.project_id, pt.level
      INTO v_parent_project, v_parent_level
      FROM public.items i
      JOIN public.product_models pm ON pm.id = i.product_model_id
      JOIN public.pki_types pt ON pt.id = pm.pki_type_id
     WHERE i.id = NEW.parent_item_id;
    IF NOT FOUND THEN RAISE EXCEPTION 'Родительское изделие не найдено'; END IF;

    IF NEW.child_item_id IS NOT NULL THEN
        SELECT i.project_id, pt.level
          INTO v_child_project, v_child_level
          FROM public.items i
          JOIN public.product_models pm ON pm.id = i.product_model_id
          JOIN public.pki_types pt ON pt.id = pm.pki_type_id
         WHERE i.id = NEW.child_item_id;
        IF NOT FOUND THEN RAISE EXCEPTION 'Комплектующее изделие не найдено'; END IF;
        IF v_parent_project <> v_child_project THEN
            RAISE EXCEPTION 'Нельзя включать в состав изделие из другого проекта';
        END IF;
        IF v_child_level >= v_parent_level THEN
            RAISE EXCEPTION 'Уровень комплектующего должен быть строго ниже уровня родительского изделия';
        END IF;

        WITH RECURSIVE descendants(item_id) AS (
            SELECT NEW.child_item_id
            UNION
            SELECT cp.child_item_id
              FROM public.composition_positions cp
              JOIN descendants d ON cp.parent_item_id = d.item_id
             WHERE cp.child_item_id IS NOT NULL
               AND (TG_OP = 'INSERT' OR cp.id <> NEW.id)
        )
        SELECT EXISTS(SELECT 1 FROM descendants WHERE item_id = NEW.parent_item_id)
          INTO v_cycle;
        IF v_cycle THEN RAISE EXCEPTION 'Циклическая вложенность состава запрещена'; END IF;

        -- Сохраняем актуальный снимок характеристик связанного Item.
        SELECT i.designation, pt.name, pm.name, m.name, c.name, i.serial_number
          INTO NEW.designation_snapshot, NEW.type_snapshot, NEW.model_snapshot,
               NEW.manufacturer_snapshot, NEW.country_snapshot, NEW.serial_snapshot
          FROM public.items i
          JOIN public.product_models pm ON pm.id = i.product_model_id
          JOIN public.pki_types pt ON pt.id = pm.pki_type_id
          LEFT JOIN public.manufacturers m ON m.id = pm.manufacturer_id
          LEFT JOIN public.countries c ON c.id = pm.country_id
         WHERE i.id = NEW.child_item_id;
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER tr_composition_validate
BEFORE INSERT OR UPDATE OF parent_item_id, child_item_id
ON public.composition_positions
FOR EACH ROW EXECUTE FUNCTION public.fn_validate_composition_position();

-- При удалении связанного Item его позиция остаётся, ссылка снимается,
-- а снимок характеристик и плановые атрибуты сохраняются.
CREATE OR REPLACE FUNCTION public.fn_snapshot_item_before_delete()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    UPDATE public.composition_positions cp
       SET designation_snapshot = OLD.designation,
           type_snapshot = pt.name,
           model_snapshot = pm.name,
           manufacturer_snapshot = m.name,
           country_snapshot = c.name,
           serial_snapshot = OLD.serial_number
      FROM public.product_models pm
      JOIN public.pki_types pt ON pt.id = pm.pki_type_id
      LEFT JOIN public.manufacturers m ON m.id = pm.manufacturer_id
      LEFT JOIN public.countries c ON c.id = pm.country_id
     WHERE pm.id = OLD.product_model_id
       AND cp.child_item_id = OLD.id;
    RETURN OLD;
END $$;
CREATE TRIGGER tr_items_snapshot_before_delete
BEFORE DELETE ON public.items
FOR EACH ROW EXECUTE FUNCTION public.fn_snapshot_item_before_delete();

-- Первоначальный Admin создаётся приложением, поскольку пароль должен быть
-- захеширован надёжным алгоритмом на стороне .NET. В SQL пароль не вставляется.

COMMIT;
