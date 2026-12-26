-- Запускать отдельно, подключившись к служебной БД postgres.
-- Скрипт создаёт новую БД. Существующую БД не удаляет.
CREATE DATABASE pki_inventory
    WITH OWNER = postgres
         ENCODING = 'UTF8'
         TEMPLATE = template0;
