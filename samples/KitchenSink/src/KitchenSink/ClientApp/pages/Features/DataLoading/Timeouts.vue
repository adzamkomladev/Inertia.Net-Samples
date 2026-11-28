<script setup lang="ts">
import { Head, Deferred, router } from '@inertiajs/vue3';
import FeatureCard from '@/components/FeatureCard.vue';
import FeatureHeader from '@/components/FeatureHeader.vue';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import AppLayout from '@/layouts/AppLayout.vue';
import { type BreadcrumbItem } from '@/types';

defineProps<{
    fast?: { value: string; generatedAt: string };
    withinLimit?: { value: string; generatedAt: string };
    tooSlow?: { value: string };
    parallelA?: { value: string; generatedAt: string };
    parallelB?: { value: string; generatedAt: string };
}>();

const breadcrumbs: BreadcrumbItem[] = [{ title: 'Data Loading' }, { title: 'Timeouts' }];
</script>

<template>
    <Head title="Timeouts" />

    <AppLayout :breadcrumbs="breadcrumbs">
        <div class="flex h-full flex-1 flex-col gap-6 p-4">
            <FeatureHeader
                title="Timeouts"
                docs="data-props/timeouts"
                controller="app/Http/Controllers/Feature/DataLoadingController.php#L88"
            >
                <code class="text-xs">.Timeout(TimeSpan)</code> bounds a prop loader. Without <code class="text-xs">.Rescue()</code> a
                timeout fails the render; with it the prop is omitted and listed in <code class="text-xs">rescuedProps</code>.
            </FeatureHeader>

            <div class="grid gap-6 lg:grid-cols-2">
                <FeatureCard title="Rescued timeout" badge="1.10" class="lg:col-span-2">
                    <template #description>
                        The loader would take 5s; it is cancelled at 200ms with
                        <code class="text-xs">.Timeout(200ms).Rescue()</code>. The prop is omitted and the page still renders.
                    </template>
                    <Deferred data="tooSlow">
                        <template #fallback>
                            <div class="h-4 w-2/3 animate-pulse rounded bg-muted" />
                        </template>
                        <template #rescue="{ reloading }">
                            <div
                                class="rounded border border-destructive/30 bg-destructive/5 p-3 text-sm text-red-700 dark:text-red-400"
                                role="status"
                                aria-live="polite"
                            >
                                <div class="font-medium">Timed out</div>
                                <div class="text-xs opacity-80">The loader missed its deadline and was rescued.</div>
                                <Button
                                    class="mt-2"
                                    variant="outline"
                                    size="sm"
                                    :disabled="reloading"
                                    title="Demo hook: sends X-Force-Success to skip the deadline"
                                    @click="
                                        router.reload({
                                            only: ['tooSlow'],
                                            headers: { 'X-Force-Success': '1' },
                                        })
                                    "
                                >
                                    {{ reloading ? 'Loading...' : 'Force success (demo)' }}
                                </Button>
                            </div>
                        </template>
                        <div role="status" aria-live="polite">
                            <Badge variant="secondary">{{ tooSlow?.value }}</Badge>
                        </div>
                    </Deferred>
                </FeatureCard>

                <FeatureCard title="Fast loader">
                    <template #description> Resolves in ~50ms, well inside its default deadline. </template>
                    <Deferred data="fast">
                        <template #fallback>
                            <div class="h-4 w-2/3 animate-pulse rounded bg-muted" />
                        </template>
                        <div class="space-y-1" role="status" aria-live="polite">
                            <Badge variant="secondary">{{ fast?.value }}</Badge>
                            <p class="font-mono text-xs text-muted-foreground">
                                {{ fast?.generatedAt }}
                            </p>
                        </div>
                    </Deferred>
                </FeatureCard>

                <FeatureCard title="Inside the deadline">
                    <template #description>
                        Takes ~200ms with
                        <code class="text-xs">.Timeout(1s)</code>.
                    </template>
                    <Deferred data="withinLimit">
                        <template #fallback>
                            <div class="h-4 w-2/3 animate-pulse rounded bg-muted" />
                        </template>
                        <div class="space-y-1" role="status" aria-live="polite">
                            <Badge variant="secondary">{{ withinLimit?.value }}</Badge>
                            <p class="font-mono text-xs text-muted-foreground">
                                {{ withinLimit?.generatedAt }}
                            </p>
                        </div>
                    </Deferred>
                </FeatureCard>
            </div>

            <FeatureCard title="Parallel loaders with deadlines">
                <template #description>
                    Both loaders run together via
                    <code class="text-xs">.Parallel()</code>; each has its own 2s deadline.
                </template>
                <div class="grid gap-4 sm:grid-cols-2">
                    <Deferred data="parallelA">
                        <template #fallback>
                            <div class="h-4 w-1/2 animate-pulse rounded bg-muted" />
                        </template>
                        <div class="text-sm" role="status" aria-live="polite">
                            <Badge variant="outline">{{ parallelA?.value }}</Badge>
                            <span class="ml-2 font-mono text-xs text-muted-foreground">{{ parallelA?.generatedAt }}</span>
                        </div>
                    </Deferred>
                    <Deferred data="parallelB">
                        <template #fallback>
                            <div class="h-4 w-1/2 animate-pulse rounded bg-muted" />
                        </template>
                        <div class="text-sm" role="status" aria-live="polite">
                            <Badge variant="outline">{{ parallelB?.value }}</Badge>
                            <span class="ml-2 font-mono text-xs text-muted-foreground">{{ parallelB?.generatedAt }}</span>
                        </div>
                    </Deferred>
                </div>
            </FeatureCard>
        </div>
    </AppLayout>
</template>
