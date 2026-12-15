-- meniq-hub Supabase Schema & Storage Setup
-- Run in Supabase SQL Editor (Project -> SQL Editor -> New Query)

-- 1. Public Storage Bucket for 4K UHD Wallpapers & Previews
INSERT INTO storage.buckets (id, name, public)
VALUES ('wallpapers', 'wallpapers', true)
ON CONFLICT (id) DO UPDATE SET public = true;

DROP POLICY IF EXISTS "Public read wallpapers" ON storage.objects;
CREATE POLICY "Public read wallpapers"
ON storage.objects FOR SELECT
TO public
USING (bucket_id = 'wallpapers');

DROP POLICY IF EXISTS "Community wallpaper upload" ON storage.objects;
CREATE POLICY "Community wallpaper upload"
ON storage.objects FOR INSERT
TO anon, authenticated
WITH CHECK (bucket_id = 'wallpapers' AND name LIKE 'community/%');

-- 2. Templates Catalog Table
CREATE TABLE IF NOT EXISTS public.templates (
  id text PRIMARY KEY,
  name text NOT NULL,
  category text NOT NULL,
  tagline text NOT NULL,
  credit text DEFAULT '',
  credit_url text DEFAULT '',
  wallpaper_4k_url text NOT NULL,
  wallpaper_preview_url text NOT NULL,
  accent_hex text NOT NULL,
  secondary_hex text DEFAULT '',
  surface_mode text NOT NULL DEFAULT 'dark',
  font_family text NOT NULL DEFAULT 'Inter',
  clock_variant text NOT NULL DEFAULT 'bottom-left-editorial',
  badge_text text DEFAULT '',
  layout_blueprint jsonb NOT NULL,
  featured boolean NOT NULL DEFAULT false,
  applies_count integer NOT NULL DEFAULT 0,
  likes_count integer NOT NULL DEFAULT 0,
  created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS idx_templates_category ON public.templates (category);
CREATE INDEX IF NOT EXISTS idx_templates_featured_applies ON public.templates (featured DESC, applies_count DESC);

-- 2b. Live Wallpaper Extensions (Idempotent for existing deployments)
ALTER TABLE public.templates ADD COLUMN IF NOT EXISTS wallpaper_type text NOT NULL DEFAULT 'static';
ALTER TABLE public.templates ADD COLUMN IF NOT EXISTS shader_id text DEFAULT '';
ALTER TABLE public.templates ADD COLUMN IF NOT EXISTS shader_uniforms jsonb NOT NULL DEFAULT '{}'::jsonb;
ALTER TABLE public.templates ADD COLUMN IF NOT EXISTS live_video_url text DEFAULT '';
CREATE INDEX IF NOT EXISTS idx_templates_wallpaper_type ON public.templates (wallpaper_type);

-- 3. Row Level Security
ALTER TABLE public.templates ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS "Public read templates" ON public.templates;
CREATE POLICY "Public read templates"
ON public.templates FOR SELECT
TO public
USING (true);

DROP POLICY IF EXISTS "Community submit templates" ON public.templates;
CREATE POLICY "Community submit templates"
ON public.templates FOR INSERT
TO anon, authenticated
WITH CHECK (featured = false);

-- 4. Atomic Telemetry Counter RPC (strictly whitelisted fields)
CREATE OR REPLACE FUNCTION public.increment_template_stat(p_id text, p_field text)
RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
BEGIN
  IF p_field = 'applies_count' THEN
    UPDATE public.templates SET applies_count = applies_count + 1 WHERE id = p_id;
  ELSIF p_field = 'likes_count' THEN
    UPDATE public.templates SET likes_count = likes_count + 1 WHERE id = p_id;
  ELSE
    RAISE EXCEPTION 'Invalid stat field: %', p_field;
  END IF;
END;
$$;

GRANT EXECUTE ON FUNCTION public.increment_template_stat(text, text) TO anon, authenticated;
