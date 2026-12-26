<script setup lang="ts">
import { usePage } from '@inertiajs/vue3';
import { SidebarInset, SidebarProvider } from '@/components/ui/sidebar';
import AppSidebar from '@/components/AppSidebar.vue';
import AppSidebarHeader from '@/components/AppSidebarHeader.vue';
import DemoResetBanner from '@/components/DemoResetBanner.vue';
import FlashToast from '@/components/FlashToast.vue';
import { useFlashToast } from '@/composables/useFlashToast';
import type { BreadcrumbItem } from '@/types';

useFlashToast();
const sidebarOpen = usePage().props.sidebarOpen;

type Props = {
    breadcrumbs?: BreadcrumbItem[];
};

withDefaults(defineProps<Props>(), {
    breadcrumbs: () => [],
});
</script>

<template>
    <SidebarProvider :default-open="sidebarOpen">
        <AppSidebar />
        <SidebarInset class="overflow-x-hidden">
            <AppSidebarHeader :breadcrumbs="breadcrumbs" />
            <DemoResetBanner />
            <slot />
        </SidebarInset>
    </SidebarProvider>
    <FlashToast />
</template>
