<script setup lang="ts">
import { Head, router } from '@inertiajs/vue3';
import CodeBlock from '@/components/CodeBlock.vue';
import FeatureCard from '@/components/FeatureCard.vue';
import FeatureHeader from '@/components/FeatureHeader.vue';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import AppLayout from '@/layouts/AppLayout.vue';
import { type BreadcrumbItem } from '@/types';

defineProps<{
    cached?: { resolution: number; generatedAt: string };
    fresh: { generatedAt: string; random: number };
}>();

const breadcrumbs: BreadcrumbItem[] = [{ title: 'Data Loading' }, { title: 'Server Cache' }];

const invalidate = () => router.post('/features/data-loading/server-cache/invalidate', {});
</script>

<template>
    <Head title="Server Cache" />

    <AppLayout :breadcrumbs="breadcrumbs">
        <div class="flex h-full flex-1 flex-col gap-6 p-4">
            <FeatureHeader
                title="Server Cache"
                docs="data-props/caching"
                controller="app/Http/Controllers/Feature/DataLoadingController.php#L128"
            >
                <code class="text-xs">.Cache(key, fresh, stale, tags)</code>
                keeps a resolved prop in the app's cache. A reload inside the fresh window reuses it;
                <code class="text-xs">IInertiaCache</code> invalidates it by tag after a write.
            </FeatureHeader>

            <div class="grid gap-6 lg:grid-cols-2">
                <FeatureCard title="Cached prop" class="min-w-0">
                    <template #description>
                        Fresh for 5 minutes and stale-while-revalidate for another 5. Reload it and the resolution counter stays put.
                    </template>
                    <template #header-action>
                        <Badge variant="secondary">resolution #{{ cached?.resolution }}</Badge>
                    </template>
                    <div class="space-y-3">
                        <div class="text-sm" role="status" aria-live="polite">
                            Generated at
                            <code class="font-mono">{{ cached?.generatedAt }}</code>
                        </div>
                        <CodeBlock
                            title="Controller:"
                            code="
                                Prop(fn)
                                  ->cache('demo:server-cache:value', 5 * 60, 5 * 60, ['demo-server-cache'])
                            "
                        />
                        <div class="flex flex-wrap gap-2">
                            <Button size="sm" @click="router.reload({ only: ['cached', 'fresh'] })"> Reload props </Button>
                            <Button variant="secondary" size="sm" @click="invalidate"> Invalidate cache + reload </Button>
                        </div>
                        <p class="text-xs text-muted-foreground">
                            Invalidation also flashes a toast, so the eviction is visible without guessing from the counter.
                        </p>
                    </div>
                </FeatureCard>

                <FeatureCard title="Uncached prop" class="min-w-0">
                    <template #description> A normal prop resolves on every request, so the random value changes on each reload. </template>
                    <div class="space-y-2 text-sm" role="status" aria-live="polite">
                        <div>
                            Generated at
                            <code class="font-mono">{{ fresh.generatedAt }}</code>
                        </div>
                        <div>
                            Random
                            <code class="font-mono" data-test="fresh-random">{{ fresh.random }}</code>
                        </div>
                        <p class="text-xs text-muted-foreground">
                            Watch the random value change while the cached resolution above stays the same.
                        </p>
                    </div>
                </FeatureCard>
            </div>
        </div>
    </AppLayout>
</template>
